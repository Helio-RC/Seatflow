using System.Reflection;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Strategies;
using SeatFlow.Core.Workspace;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 整排移动的策略页互斥交互与工作台生成前校验。
/// </summary>
public class RowShiftUiTests
{
    private const string VenueId = "v1";
    private const string DatasetId = "d1";

    private static StrategyDisplayInfo Info(
        string id,
        string name,
        int priority,
        bool enabled,
        params string[] exclusiveWith) => new()
        {
            Id = id,
            DisplayName = name,
            Source = "builtin",
            Priority = priority,
            DefaultPriority = priority,
            IsEnabled = enabled,
            DefaultEnabled = enabled,
            Visible = true,
            IsIndependent = true,
            ExclusiveWith = [.. exclusiveWith],
            Messages = new Dictionary<string, Dictionary<string, string>>()
        };

    private static StrategyDisplayInfo RowShiftInfo(bool enabled)
        => Info("RowShift", "整排移动", 90, enabled,
            "RandomFill", "FrontRowRotation", "HeightPriority", "SnakeOrder", "Defrag");

    private static StrategyDisplayInfo RandomFillInfo(bool enabled)
        => Info("RandomFill", "随机填充", 1, enabled);

    private static IApplicationFacade CreateStrategyFacade(params StrategyDisplayInfo[] infos)
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.GetStrategiesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(infos.ToList()));
        facade.ListStudentDatasetsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([]));
        facade.ListVenueSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VenueSummary>>([]));
        return facade;
    }

    private static StrategyConfigurationViewModel CreateStrategyVm(IApplicationFacade facade)
        => new(facade, new ShellLayoutService(), NullDialogService.Instance, new DialogGate());

    [AvaloniaFact]
    public async Task 启用整排移动_自动关闭所有互斥策略并提示()
    {
        var facade = CreateStrategyFacade(
            RowShiftInfo(enabled: false),
            Info("RandomFill", "随机填充", 1, true),
            Info("FixedSeat", "固定座位", 100, true),
            Info("FrontRowRotation", "前排轮换", 50, true),
            Info("HeightPriority", "身高优先", 60, true),
            Info("SnakeOrder", "蛇形顺序", 10, true),
            Info("Defrag", "碎片整理", 0, true));
        var vm = CreateStrategyVm(facade);
        await vm.OnEnterAsync(CancellationToken.None);

        var rowShift = vm.Strategies.Single(s => s.Id == "RowShift");
        rowShift.IsEnabled = true;

        rowShift.IsEnabled.Should().BeTrue();
        vm.Strategies.Where(s => s.Id is not ("RowShift" or "FixedSeat"))
            .Should().OnlyContain(s => !s.IsEnabled);
        vm.Strategies.Single(s => s.Id == "FixedSeat").IsEnabled.Should().BeTrue();
        vm.StatusMessage.Should().Contain("整排移动");
        vm.StatusMessage.Should().Contain("随机填充");
        vm.StatusMessage.Should().Contain("前排轮换");
        vm.HasChanges.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task 启用随机填充_自动关闭整排移动()
    {
        var facade = CreateStrategyFacade(
            RowShiftInfo(enabled: true),
            RandomFillInfo(enabled: false));
        var vm = CreateStrategyVm(facade);
        await vm.OnEnterAsync(CancellationToken.None);

        var randomFill = vm.Strategies.Single(s => s.Id == "RandomFill");
        randomFill.IsEnabled = true;

        randomFill.IsEnabled.Should().BeTrue();
        vm.Strategies.Single(s => s.Id == "RowShift").IsEnabled.Should().BeFalse();
        vm.StatusMessage.Should().Contain("整排移动");
    }

    [AvaloniaFact]
    public async Task 载入冲突配置_保留原有策略并关闭整排移动()
    {
        var facade = CreateStrategyFacade(
            RowShiftInfo(enabled: true),
            RandomFillInfo(enabled: true),
            Info("FrontRowRotation", "前排轮换", 50, true));
        var vm = CreateStrategyVm(facade);

        await vm.OnEnterAsync(CancellationToken.None);

        vm.Strategies.Single(s => s.Id == "RandomFill").IsEnabled.Should().BeTrue();
        vm.Strategies.Single(s => s.Id == "FrontRowRotation").IsEnabled.Should().BeTrue();
        vm.Strategies.Single(s => s.Id == "RowShift").IsEnabled.Should().BeFalse();
        vm.HasChanges.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task 详情启用整排移动后_保存当前会同步保存互斥项()
    {
        var facade = CreateStrategyFacade(
            RowShiftInfo(enabled: false),
            RandomFillInfo(enabled: true));
        facade.SaveStrategyConfigAsync(
                Arg.Any<string>(),
                Arg.Any<StrategyConfig>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        var vm = CreateStrategyVm(facade);
        await vm.OnEnterAsync(CancellationToken.None);

        vm.SelectedStrategy = vm.Strategies.Single(s => s.Id == "RowShift");
        await WaitUntilAsync(() => vm.SelectedDetail?.Id == "RowShift");
        vm.EditIsEnabled = true;
        vm.Strategies.Single(s => s.Id == "RandomFill").IsEnabled.Should().BeFalse();

        await vm.SaveCurrentConfigCommand.ExecuteAsync(null);

        await facade.Received(1).SaveStrategyConfigAsync(
            "RowShift",
            Arg.Is<StrategyConfig>(c => c.IsEnabled),
            Arg.Any<CancellationToken>());
        await facade.Received(1).SaveStrategyConfigAsync(
            "RandomFill",
            Arg.Is<StrategyConfig>(c => !c.IsEnabled),
            Arg.Any<CancellationToken>());
        vm.HasChanges.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 载入冲突配置_显示互斥提示对话框()
    {
        var facade = CreateStrategyFacade(
            RowShiftInfo(enabled: true),
            RandomFillInfo(enabled: true));
        var dialog = Substitute.For<IDialogService>();
        dialog.ShowWarningAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.CompletedTask);
        var vm = new StrategyConfigurationViewModel(facade, new ShellLayoutService(), dialog, new DialogGate());

        await vm.OnEnterAsync(CancellationToken.None);

        await dialog.Received(1).ShowWarningAsync(
            Resources.Strategy_ExclusiveConflict,
            Arg.Is<string>(s => s.Contains("整排移动")));
    }

    private static ClassroomLayoutDefinition CreateLayout(bool polar = false)
        => polar
            ? new ClassroomLayoutDefinition
            {
                Id = VenueId,
                Name = "极坐标会场",
                LayoutType = LayoutType.Polar,
                Metadata = new PolarLayoutMetadata { Rings = 1, SeatsPerRing = 2 },
                Seats =
                [
                    new PolarSeat { Id = "p1", Ring = 1, Radius = 1, AngleDegrees = 0 },
                    new PolarSeat { Id = "p2", Ring = 1, Radius = 1, AngleDegrees = 180 }
                ]
            }
            : new ClassroomLayoutDefinition
            {
                Id = VenueId,
                Name = "网格会场",
                LayoutType = LayoutType.Grid,
                Metadata = new GridLayoutMetadata { Rows = 1, Columns = 1 },
                Seats = [new GridSeat { Id = "seat1", Row = 1, Column = 1 }]
            };

    private static List<Student> CreateStudents()
        => [new Student { Id = "s1", Name = "张三" }];

    private static SeatingWorkspace CreateWorkspace(bool executed = false, bool bootstrapped = false)
    {
        var workspace = new SeatingWorkspace(
            CreateStudents(),
            new Seat[] { new GridSeat { Id = "seat1", Row = 1, Column = 1 } });
        if (executed)
            workspace.MarkStrategyExecuted(RowShiftStrategy.StrategyId);
        if (bootstrapped)
            workspace.MarkStrategyBootstrapped(RowShiftStrategy.StrategyId);
        return workspace;
    }

    private static (SeatingArrangementViewModel Vm, IApplicationFacade Facade, IArrangementCounterService Counter)
        CreateWorkbenchVm(
            ClassroomLayoutDefinition layout,
            IReadOnlyList<StrategyDisplayInfo> strategies)
    {
        var facade = Substitute.For<IApplicationFacade>();
        var counter = Substitute.For<IArrangementCounterService>();
        facade.LoadVenueAsync(VenueId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(layout));
        facade.LoadStudentDatasetAsync(DatasetId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<List<Student>?>(CreateStudents()));
        facade.GetStrategiesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(strategies.ToList()));
        var selection = StrategyConflictRules.Resolve(
            StrategyConflictRules.CreateActivationEntries(strategies.ToList()));
        facade.GetEffectiveStrategySelectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(selection));

        var vm = new SeatingArrangementViewModel(
            facade,
            Substitute.For<IFileService>(),
            counter,
            new ShellLayoutService(),
            new WelcomeCardViewModel(NullDialogService.Instance),
            Substitute.For<IServiceProvider>(),
            NullDialogService.Instance);
        return (vm, facade, counter);
    }

    private static async Task PrepareSelectedAsync(SeatingArrangementViewModel vm)
    {
        vm.SelectedVenue = new VenueItem(VenueId, "测试会场");
        await WaitUntilAsync(() => vm.HasLayoutForGeneration);
        vm.SelectedDataset = new StudentDatasetInfo { Id = DatasetId, Name = "测试名单" };
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var started = Environment.TickCount64;
        while (!condition() && Environment.TickCount64 - started < timeoutMs)
            await Task.Delay(15);

        if (!condition())
            throw new TimeoutException($"等待条件超时（{timeoutMs}ms）");
    }

    [AvaloniaFact]
    public async Task 非Grid会场_整排移动阻止生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(polar: true),
            [RowShiftInfo(enabled: true)]);
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("Grid");
        await facade.DidNotReceive().GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 会场从Polar改为Grid后_按最新布局放行生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(polar: true),
            [RowShiftInfo(enabled: true)]);
        await PrepareSelectedAsync(vm);
        facade.LoadVenueAsync(VenueId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(CreateLayout()));
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace()));

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        await facade.Received(1).GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 上一轮整排移动结果未保存_阻止再次生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace(executed: true)));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);
        vm.HasUnsavedChanges.Should().BeTrue();

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("尚未保存");
        await facade.Received(1).GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
        await facade.DidNotReceive().CreateSnapshotAsync(
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 首次无基准_生成后自动保存初始快照并标记为已保存()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace(
                executed: true,
                bootstrapped: true)));
        facade.CreateSnapshotAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingSnapshot?>(new SeatingSnapshot()));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        await facade.Received(1).CreateSnapshotAsync(
            Arg.Is<string>(s => s.Contains("整排移动初始排座")),
            Arg.Any<CancellationToken>());
        vm.HasUnsavedChanges.Should().BeFalse();
        vm.StatusMessage.Should().Contain("自动保存");
    }

    [AvaloniaFact]
    public async Task 整排移动启用时_长按连续生成被禁用()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        await PrepareSelectedAsync(vm);

        await vm.StartContinuousGenerateAsync();

        vm.StatusMessage.Should().Contain("连续生成");
        vm.IsContinuousGenerating.Should().BeFalse();
        await facade.DidNotReceive().GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 整排移动被互斥归一化关闭时_不阻止再次生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true), RandomFillInfo(enabled: true)]);
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace(executed: true)));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);
        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        await facade.Received(2).GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 策略查询失败_阻止生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        facade.GetEffectiveStrategySelectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<StrategyConflictRules.StrategyExecutionResolution>(
                new InvalidOperationException("boom")));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("读取策略配置失败");
        await facade.DidNotReceive().GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 策略查询返回空结果_阻止生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        facade.GetEffectiveStrategySelectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<StrategyConflictRules.StrategyExecutionResolution>(null!));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("读取策略配置失败");
        await facade.DidNotReceive().GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 首次自动保存失败_保留未保存状态并提示()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace(executed: true, bootstrapped: true)));
        facade.CreateSnapshotAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingSnapshot?>(null));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        vm.HasUnsavedChanges.Should().BeTrue();
        vm.StatusMessage.Should().Contain("自动保存失败");

        await vm.GenerateSeatingCommand.ExecuteAsync(null);
        await facade.Received(1).GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 临时修改态_跳过初始快照自动保存并提示()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        typeof(SeatingArrangementViewModel)
            .GetField("_importedTemporary", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, true);
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace(executed: true, bootstrapped: true)));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        await facade.DidNotReceive().CreateSnapshotAsync(
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
        vm.HasUnsavedChanges.Should().BeTrue();
        vm.StatusMessage.Should().Contain("临时修改态");
    }

    [AvaloniaFact]
    public async Task 手动保存后_允许再次生成()
    {
        var (vm, facade, _) = CreateWorkbenchVm(
            CreateLayout(),
            [RowShiftInfo(enabled: true)]);
        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(CreateWorkspace(executed: true)));
        facade.CreateSnapshotAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingSnapshot?>(new SeatingSnapshot()));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);
        await vm.SaveToSnapshotCommand.ExecuteAsync(null);
        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        await facade.Received(2).GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 整排移动结果保存后的手动微调_不阻止再次生成()
    {
        var seats = new List<Seat>
        {
            new GridSeat { Id = "seat1", Row = 1, Column = 1 },
            new GridSeat { Id = "seat2", Row = 1, Column = 2 }
        };
        var layout = new ClassroomLayoutDefinition
        {
            Id = VenueId,
            Name = "网格会场",
            LayoutType = LayoutType.Grid,
            Metadata = new GridLayoutMetadata { Rows = 1, Columns = 2 },
            Seats = seats
        };
        var (vm, facade, _) = CreateWorkbenchVm(
            layout,
            [RowShiftInfo(enabled: true)]);
        var students = new List<Student>
        {
            new() { Id = "s1", Name = "张三" },
            new() { Id = "s2", Name = "李四" }
        };
        var workspace = new SeatingWorkspace(students, seats);
        workspace.TryAssignSeat("seat1", "s1", out _).Should().BeTrue();
        workspace.MarkStrategyExecuted(RowShiftStrategy.StrategyId);

        facade.GenerateSeatingAsync(
                Arg.Any<SeatingRequest>(),
                Arg.Any<IProgress<SeatingProgress>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(workspace));
        facade.CreateSnapshotAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingSnapshot?>(new SeatingSnapshot()));
        facade.ExecuteCommandAsync(
                Arg.Any<SeatFlow.Application.Commands.IUndoableCommand>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<bool>())
            .Returns(Task.FromResult(true));
        await PrepareSelectedAsync(vm);

        await vm.GenerateSeatingCommand.ExecuteAsync(null);
        await vm.SaveToSnapshotCommand.ExecuteAsync(null);
        await vm.ExecuteDropAsync("s2", null, "seat2");
        vm.HasUnsavedChanges.Should().BeTrue();

        await vm.GenerateSeatingCommand.ExecuteAsync(null);

        await facade.Received(2).GenerateSeatingAsync(
            Arg.Any<SeatingRequest>(),
            Arg.Any<IProgress<SeatingProgress>>(),
            Arg.Any<CancellationToken>());
    }
}
