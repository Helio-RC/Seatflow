using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SeatFlow.Core.Providers;
using Serilog;

namespace SeatFlow.Application.Tests.Services;

/// <summary>
/// 整排移动的应用层集成测试：用真实 DI 与临时数据目录验证基准快照、冲突归一化、
/// 首次随机初始化和非 Grid 阻止。
/// </summary>
public class RowShiftGenerationTests : IDisposable
{
    private const string VenueId = "venue-rowshift";
    private const string DatasetId = "dataset-rowshift";
    private readonly string _tempDir;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RowShiftGenerationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"seatflow-rowshift-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Log.CloseAndFlush();
        for (int i = 0; i < 3; i++)
        {
            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, true);
                break;
            }
            catch (IOException) when (i < 2)
            {
                Thread.Sleep(150);
            }
        }
        GC.SuppressFinalize(this);
    }

    private sealed record Environment(
        ServiceProvider Provider,
        IApplicationFacade Facade,
        string RosterPath,
        ClassroomLayoutDefinition Layout);

    private async Task<Environment> CreateEnvironmentAsync(
        List<Student> students,
        LayoutType layoutType = LayoutType.Grid)
    {
        var services = new ServiceCollection();
        services.AddSeatFlowApplication(_tempDir);
        var provider = services.BuildServiceProvider();
        var facade = provider.GetRequiredService<IApplicationFacade>();

        var datasetRepo = provider.GetRequiredService<IStudentDatasetRepository>();
        await datasetRepo.SaveAsync(DatasetId, "测试名单", students, null, Ct);

        ClassroomLayoutDefinition layout = layoutType switch
        {
            LayoutType.Polar => new ClassroomLayoutDefinition
            {
                Id = VenueId,
                Name = "极坐标会场",
                LayoutType = LayoutType.Polar,
                Metadata = new PolarLayoutMetadata { Rings = 1, SeatsPerRing = 2, FrontRowCount = 1 },
                Seats =
                [
                    new PolarSeat { Id = "P1", Ring = 1, Radius = 1, AngleDegrees = 0 },
                    new PolarSeat { Id = "P2", Ring = 1, Radius = 1, AngleDegrees = 180 }
                ]
            },
            _ => new ClassroomLayoutDefinition
            {
                Id = VenueId,
                Name = "网格会场",
                LayoutType = LayoutType.Grid,
                Metadata = new GridLayoutMetadata { Rows = 2, Columns = 2 },
                Seats =
                [
                    new GridSeat { Id = "R1C1", Row = 1, Column = 1 },
                    new GridSeat { Id = "R1C2", Row = 1, Column = 2 },
                    new GridSeat { Id = "R2C1", Row = 2, Column = 1 },
                    new GridSeat { Id = "R2C2", Row = 2, Column = 2 }
                ]
            }
        };
        var venueRepo = provider.GetRequiredService<IVenueRepository>();
        await venueRepo.SaveAsync(VenueId, layout, Ct);

        var rosterPath = Path.Combine(_tempDir, "roster.json");
        var rosterJson = JsonSerializer.Serialize(new RosterFile { Version = "1.0", Students = students });
        await File.WriteAllTextAsync(rosterPath, rosterJson, Ct);

        return new Environment(provider, facade, rosterPath, layout);
    }

    private static SeatingRequest CreateRequest(Environment env)
        => new()
        {
            LayoutId = VenueId,
            DatasetId = DatasetId,
            StudentDataSource = env.RosterPath,
            Description = "测试"
        };

    private static async Task ConfigureRowShiftAsync(IApplicationFacade facade, bool enabled = true)
        => await facade.SaveStrategyConfigAsync("RowShift", new StrategyConfig
        {
            Source = "builtin",
            Priority = 90,
            IsEnabled = enabled,
            Parameters = new Dictionary<string, object?>
            {
                ["Direction"] = "Backward",
                ["RowCount"] = 1,
                ["DiagonalColumnCount"] = 1
            }
        }, Ct);

    private static async Task ConfigureStrategyAsync(IApplicationFacade facade, string id, bool enabled, int priority)
        => await facade.SaveStrategyConfigAsync(id, new StrategyConfig
        {
            Source = "builtin",
            Priority = priority,
            IsEnabled = enabled,
            Parameters = []
        }, Ct);

    [Fact]
    public async Task GetStrategies_RowShiftExposesExclusiveWithAndParameters()
    {
        var env = await CreateEnvironmentAsync([new Student { Id = "s1", Name = "学生1" }]);
        using var _ = env.Provider;

        var info = (await env.Facade.GetStrategiesAsync(Ct))
            .Single(s => s.Id == RowShiftStrategy.StrategyId);

        info.ExclusiveWith.Should().BeEquivalentTo(
            ["RandomFill", "FrontRowRotation", "HeightPriority", "SnakeOrder", "Defrag"]);
        info.ParameterDefinitions.Should().Contain(p => p.Name == "Direction");
        info.ParameterDefinitions.Should().Contain(p => p.Name == "RowCount");
        info.ParameterDefinitions.Should().Contain(p => p.Name == "DiagonalColumnCount");

        var selection = await env.Facade.GetEffectiveStrategySelectionAsync(Ct);
        selection.EffectiveEnabledIds.Should().Contain("RandomFill");
        selection.EffectiveEnabledIds.Should().NotContain(RowShiftStrategy.StrategyId);
    }

    [Fact]
    public async Task SaveStrategyConfig_NumberInputDoubles_AreAppliedImmediately()
    {
        var env = await CreateEnvironmentAsync([new Student { Id = "s1", Name = "学生1" }]);
        using var _ = env.Provider;

        await env.Facade.SaveStrategyConfigAsync("RowShift", new StrategyConfig
        {
            Source = "builtin",
            Priority = 90,
            IsEnabled = true,
            Parameters = new Dictionary<string, object?>
            {
                ["Direction"] = "DiagonalForwardLeft",
                ["RowCount"] = 2d,
                ["DiagonalColumnCount"] = 3d
            }
        }, Ct);

        var strategy = env.Provider.GetServices<ISeatingStrategy>()
            .OfType<RowShiftStrategy>()
            .Single();
        strategy.Config.Direction.Should().Be(RowShiftDirection.DiagonalForwardLeft);
        strategy.Config.RowCount.Should().Be(2);
        strategy.Config.DiagonalColumnCount.Should().Be(3);
    }

    [Fact]
    public async Task Generate_RowShift_MovesFromLatestSnapshotOfSameVenueAndDataset()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;

        // 第一次用随机填充生成基准并保存快照。
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: true, priority: 1);
        var baseWorkspace = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);
        var basePlan = baseWorkspace.BuildSeatingPlan().Assignments;
        await env.Facade.CreateSnapshotAsync("基准", Ct);

        // 第二次启用整排移动（向后移动 1 排），关闭随机填充。
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);
        var moved = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);
        var movedPlan = moved.BuildSeatingPlan().Assignments;

        moved.WasStrategyExecuted(RowShiftStrategy.StrategyId).Should().BeTrue();
        moved.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeFalse();
        foreach (var (seatId, studentId) in basePlan)
        {
            var sourceSeat = env.Layout.Seats.OfType<GridSeat>().Single(s => s.Id == seatId);
            int targetRow = sourceSeat.Row == 2 ? 1 : sourceSeat.Row + 1;
            string targetSeatId = $"R{targetRow}C{sourceSeat.Column}";
            movedPlan.Should().ContainKey(targetSeatId).WhoseValue.Should().Be(studentId);
        }
    }

    [Fact]
    public async Task Generate_RowShift_WithoutSnapshot_BootstrapsRandomSeating()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;

        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var workspace = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        workspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue();
        workspace.WasStrategyExecuted(RowShiftStrategy.StrategyId).Should().BeTrue();
        workspace.WasStrategyExecuted("RandomFill").Should().BeFalse();
        workspace.WasStrategyExecuted("DeskMate").Should().BeFalse();
        workspace.Messages.Should().Contain(m => m.MessageKey == RowShiftStrategy.BootstrapMessageKey);
        workspace.BuildSeatingPlan().Assignments.Should().HaveCount(4);
    }

    [Fact]
    public async Task Generate_AfterSavingBootstrapSnapshot_UsesItAsNextBase()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var initial = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);
        initial.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue();
        var initialPlan = initial.BuildSeatingPlan().Assignments;
        await env.Facade.CreateSnapshotAsync("初始排座", Ct);

        var moved = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        moved.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeFalse();
        moved.WasStrategyExecuted(RowShiftStrategy.StrategyId).Should().BeTrue();
        foreach (var (seatId, studentId) in initialPlan)
        {
            var sourceSeat = env.Layout.Seats.OfType<GridSeat>().Single(s => s.Id == seatId);
            int targetRow = sourceSeat.Row == 2 ? 1 : sourceSeat.Row + 1;
            moved.BuildSeatingPlan().Assignments[$"R{targetRow}C{sourceSeat.Column}"]
                .Should().Be(studentId);
        }
    }

    [Fact]
    public async Task Generate_RequestOnlyGridLayout_BootstrapsAndSucceeds()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var request = new SeatingRequest
        {
            StudentDataSource = env.RosterPath,
            DatasetId = DatasetId,
            LayoutType = LayoutType.Grid,
            LayoutParameters = new Dictionary<string, object>
            {
                ["Rows"] = 2,
                ["Columns"] = 2
            }
        };

        var workspace = await env.Facade.GenerateSeatingAsync(request, cancellationToken: Ct);

        workspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue();
        workspace.BuildSeatingPlan().Assignments.Should().HaveCount(4);
    }

    [Fact]
    public async Task Generate_LatestMatchingSnapshotWithoutEmbeddedLayout_Bootstraps()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: true, priority: 1);
        await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);
        await env.Facade.CreateSnapshotAsync("基准", Ct);

        var repo = env.Provider.GetRequiredService<ISeatingSnapshotRepository>();
        await repo.SaveAsync(new SeatingSnapshot
        {
            Id = Guid.NewGuid().ToString("N"),
            LayoutId = VenueId,
            DatasetId = DatasetId,
            CreatedAt = DateTime.Now.AddMinutes(1),
            SeatAssignments = new Dictionary<string, string> { ["R1C1"] = "s1" }
        }, Ct);
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var workspace = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        workspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue(
            "最新匹配快照缺少嵌入布局时不能回退到旧快照");
    }

    [Fact]
    public async Task Generate_ConflictingExternalConfig_KeepsOriginalStrategiesAndSkipsRowShift()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;

        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: true, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var workspace = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_ConflictAutoDisabled");
        workspace.WasStrategyExecuted(RowShiftStrategy.StrategyId).Should().BeFalse();
        workspace.BuildSeatingPlan().Assignments.Should().HaveCount(4);
    }

    [Fact]
    public async Task GetEffectiveStrategySelection_ResolvesConflictConsistentlyWithGeneration()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: true, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var selection = await env.Facade.GetEffectiveStrategySelectionAsync(Ct);

        selection.DisabledByConflictIds.Should().Contain(RowShiftStrategy.StrategyId);
        selection.EffectiveEnabledIds.Should().Contain("RandomFill");
        selection.EffectiveEnabledIds.Should().NotContain(RowShiftStrategy.StrategyId);
    }

    [Fact]
    public async Task Generate_ConflictNormalizationRunsBeforeRequestStrategyFilter()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: true, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var request = CreateRequest(env);
        request.UseDefaultStrategies = false;
        request.StrategyIds = [RowShiftStrategy.StrategyId];
        var workspace = await env.Facade.GenerateSeatingAsync(request, cancellationToken: Ct);

        workspace.WasStrategyExecuted(RowShiftStrategy.StrategyId).Should().BeFalse();
        workspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeFalse();
        workspace.BuildSeatingPlan().Assignments.Should().BeEmpty(
            "请求只保留 RowShift 时，之前因与 RandomFill 冲突而被归一化关闭的 RowShift 也不应恢复执行");
    }

    [Fact]
    public async Task Generate_RowShiftOnPolar_ThrowsWithoutProducingPartialResult()
    {
        var students = new List<Student> { new() { Id = "s1", Name = "学生1" } };
        var env = await CreateEnvironmentAsync(students, LayoutType.Polar);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        var act = async () => await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Grid*");
        (await env.Facade.GetCurrentWorkspaceAsync(Ct)).Should().BeNull();
        (await env.Facade.GetCurrentLayoutAsync(Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Rollback_RestoredStateBecomesLatestRowShiftBaseInsteadOfAutoBackup()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await ConfigureRowShiftAsync(env.Facade);

        // 首次无基准：随机初始化并保存为 initial 快照。
        var initialWorkspace = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);
        var initialPlan = initialWorkspace.BuildSeatingPlan().Assignments;
        var initialSnapshot = await env.Facade.CreateSnapshotAsync("initial", Ct);
        initialSnapshot.Should().NotBeNull();

        // 把当前工作区变为空白后回滚到 initial，验证回滚前后的自动快照不参与基准选择。
        await env.Facade.CreateEmptyWorkspaceAsync(VenueId, DatasetId, Ct);
        await env.Facade.RollbackToSnapshotAsync(initialSnapshot!.Id, Ct);

        var repo = env.Provider.GetRequiredService<ISeatingSnapshotRepository>();
        var snapshots = await repo.ListByVenueAsync(VenueId, Ct);
        snapshots.Should().Contain(s => SnapshotLayoutHelper.IsRollbackBackup(s));
        var latestNormal = snapshots
            .Where(s => !SnapshotLayoutHelper.IsRollbackBackup(s))
            .OrderByDescending(s => s.CreatedAt)
            .First();
        latestNormal.Description.Should().StartWith("回滚后状态");
        latestNormal.SeatAssignments.Should().BeEquivalentTo(initialPlan);

        var moved = await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        moved.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeFalse();
        moved.WasStrategyExecuted(RowShiftStrategy.StrategyId).Should().BeTrue();
        foreach (var (seatId, studentId) in initialPlan)
        {
            var sourceSeat = env.Layout.Seats.OfType<GridSeat>().Single(s => s.Id == seatId);
            int targetRow = sourceSeat.Row == 2 ? 1 : sourceSeat.Row + 1;
            moved.BuildSeatingPlan().Assignments[$"R{targetRow}C{sourceSeat.Column}"]
                .Should().Be(studentId);
        }
    }

    [Fact]
    public async Task Generate_RestoresDecimalPersistedParametersFromJson()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await ConfigureStrategyAsync(env.Facade, "RandomFill", enabled: false, priority: 1);
        await env.Facade.SaveStrategyConfigAsync("RowShift", new StrategyConfig
        {
            Source = "builtin",
            Priority = 90,
            IsEnabled = true,
            Parameters = new Dictionary<string, object?>
            {
                ["Direction"] = "Backward",
                ["RowCount"] = 2.4d,
                ["DiagonalColumnCount"] = 1.6d
            }
        }, Ct);

        await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        var strategy = env.Provider.GetServices<ISeatingStrategy>()
            .OfType<RowShiftStrategy>()
            .Single();
        strategy.Config.Direction.Should().Be(RowShiftDirection.Backward);
        strategy.Config.RowCount.Should().Be(2);
        strategy.Config.DiagonalColumnCount.Should().Be(2);
    }

    [Fact]
    public async Task Generate_RestoresExistingNumberInputDecimalParametersFromJson()
    {
        var students = Enumerable.Range(1, 4)
            .Select(i => new Student { Id = $"s{i}", Name = $"学生{i}" })
            .ToList();
        var env = await CreateEnvironmentAsync(students);
        using var _ = env.Provider;
        await env.Facade.SaveStrategyConfigAsync("FrontRowRotation", new StrategyConfig
        {
            Source = "builtin",
            Priority = 50,
            IsEnabled = true,
            Parameters = new Dictionary<string, object?>
            {
                ["HistoryWeight"] = 2.6d,
                ["NeedsFrontRowBonus"] = 1000.4d,
                ["FrontRowCount"] = 1.2d,
                ["HistoryWindowSize"] = 10.6d
            }
        }, Ct);

        await env.Facade.GenerateSeatingAsync(CreateRequest(env), cancellationToken: Ct);

        var strategy = env.Provider.GetServices<ISeatingStrategy>()
            .OfType<FrontRowRotationStrategy>()
            .Single();
        strategy.Config.HistoryWeight.Should().Be(3);
        strategy.Config.NeedsFrontRowBonus.Should().Be(1000);
        strategy.Config.FrontRowCount.Should().Be(1);
        strategy.Config.HistoryWindowSize.Should().Be(11);
    }

}
