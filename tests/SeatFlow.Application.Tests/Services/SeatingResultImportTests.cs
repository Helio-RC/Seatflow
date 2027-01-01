using Microsoft.Extensions.Logging;
using OfficeOpenXml;
using SeatFlow.Core.Exporters;
using SeatFlow.Core.Interfaces;
using SeatFlow.Core.Providers;
using SeatFlow.Core.Services;
using SeatFlow.Infrastructure.Exporters;
using SeatFlow.Infrastructure.Migration;
using SeatFlow.Infrastructure.Providers;
using SeatFlow.Infrastructure.Readers;
using SeatFlow.Infrastructure.Serialization;
using SeatFlow.Infrastructure.Utils;

namespace SeatFlow.Application.Tests.Services;

/// <summary>
/// 导入三步：Parse → Prepare（按可见文本回填 + 落盘计划）→ Commit（写文件 + 写快照 + 设置工作区）。
/// </summary>
public class SeatingResultImportTests
{
    private static ClassroomLayoutDefinition CreateLayout(int rows = 1, int columns = 2)
    {
        var layout = new ClassroomLayoutDefinition
        {
            Id = "v1",
            Name = "教室",
            LayoutType = LayoutType.Grid,
            Metadata = new GridLayoutMetadata { Rows = rows, Columns = columns, HasPodium = false }
        };
        for (var r = 1; r <= rows; r++)
            for (var c = 1; c <= columns; c++)
                layout.Seats.Add(new GridSeat { Id = $"s{(r - 1) * columns + c}", Row = r, Column = c });
        return layout;
    }

    private sealed record Harness(
        ApplicationFacade Facade,
        IVenueRepository VenueRepo,
        IStudentDatasetRepository DatasetRepo,
        List<SeatingSnapshot> Snapshots);

    private static Harness CreateHarness()
    {
        var serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider.GetService(typeof(ISeatingResultReader))
            .Returns(new XlsxSeatingResultReader());

        var snapshots = new List<SeatingSnapshot>();
        var snapshotRepo = Substitute.For<ISeatingSnapshotRepository>();
        snapshotRepo.SaveAsync(Arg.Do<SeatingSnapshot>(s => snapshots.Add(s)), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var exporter = new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>());
        var appSettingsRepo = Substitute.For<IAppSettingsRepository>();
        appSettingsRepo.LoadAsync(Arg.Any<CancellationToken>()).Returns(new AppSettings { MaxSnapshotsPerVenue = 0 });

        var venueRepo = Substitute.For<IVenueRepository>();
        var datasetRepo = Substitute.For<IStudentDatasetRepository>();
        var manifestProvider = Substitute.For<StrategyManifestProvider>();
        var strategyConfigRepo = new StrategyConfigFileRepository("/tmp/dummy_config_dir",
            new FileMigrationService([]),
            Substitute.For<ILogger<StrategyConfigFileRepository>>());
        var datasetConfigRepo = new StrategyDatasetConfigRepository("/tmp/dummy_config_dir",
            new FileMigrationService([]),
            Substitute.For<ILogger<StrategyDatasetConfigRepository>>());
        var seatSetsService = Substitute.For<ISeatSetsService>();

        var facade = new ApplicationFacade(
            serviceProvider,
            snapshotRepo,
            new ISeatingPlanExporter[] { exporter },
            appSettingsRepo,
            venueRepo,
            datasetRepo,
            manifestProvider,
            strategyConfigRepo,
            datasetConfigRepo,
            seatSetsService,
            Substitute.For<ILogger<ApplicationFacade>>(),
            new XlsxSeatingResultReader());

        return new Harness(facade, venueRepo, datasetRepo, snapshots);
    }

    private static SeatingRecoveryPayload CreatePayload(
        List<Student>? students = null,
        List<string>? marks = null,
        ClassroomLayoutDefinition? layout = null)
    {
        layout ??= CreateLayout();
        students ??= [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "李四" }];

        var venueFile = new VenueFile
        {
            Version = FileVersionInfo.GetCurrentVersion("venue"),
            VenueId = layout.Id,
            Layout = layout
        };
        venueFile.ContentHash = ContentHashHelper.ComputeVenueContentHash(venueFile);

        var rosterFile = new RosterFile
        {
            Version = FileVersionInfo.GetCurrentVersion("roster"),
            Description = "一班",
            Students = students
        };
        rosterFile.StudentsHash = ContentHashHelper.ComputeRosterStudentsHash(students);

        var grid = new RecoveryGrid
        {
            LayoutType = nameof(LayoutType.Grid),
            RowCount = 1,
            ColCount = 2
        };
        grid.Cells.Add(new RecoveryGridCell { R = 1, C = 1, Kind = RecoveryGridCellKinds.Seat, SeatId = "s1" });
        grid.Cells.Add(new RecoveryGridCell { R = 1, C = 2, Kind = RecoveryGridCellKinds.Seat, SeatId = "s2" });

        return new SeatingRecoveryPayload
        {
            Venue = new RecoveryVenue { Id = layout.Id, Name = layout.Name, ContentHash = venueFile.ContentHash, File = venueFile },
            Roster = new RecoveryRoster { Id = "d1", Name = "一班", StudentsHash = rosterFile.StudentsHash, File = rosterFile },
            Grid = grid,
            Marks = marks ?? [],
            ExpectedAssignments = new() { ["s1"] = students[0].Id }
        };
    }

    private static SeatingResultParse CreateParse(SeatingRecoveryPayload payload, params GridCellText[] cells)
        => new() { Status = SeatingResultStatus.Ok, Payload = payload, CellTexts = cells, PayloadSha256 = "sha" };

    [Fact]
    public async Task Prepare_MatchesByVisibleText_AndIgnoresInvisibleChars()
    {
        var harness = CreateHarness();
        var payload = CreatePayload();
        var parse = CreateParse(payload,
            new GridCellText(1, 1, "s1", "张\u200B三", null),
            new GridCellText(1, 2, "s2", " 李四 ", null));

        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        plan.Assignments.Should().HaveCount(2);
        plan.Assignments["s1"].Should().Be("stu-1");
        plan.Assignments["s2"].Should().Be("stu-2");
        plan.Issues.Should().NotContain(i => i.Kind == SeatingResultIssueKind.UnknownText);
    }

    [Fact]
    public async Task Prepare_TeacherViewExport_AssignsSameSeats()
    {
        var harness = CreateHarness();
        var layout = CreateLayout(rows: 2, columns: 2);
        var workspace = new SeatingWorkspace(
            [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "李四" }, new Student { Id = "stu-3", Name = "王五" }],
            layout.Seats);
        workspace.TryAssignSeat("s1", "stu-1", out _);
        workspace.TryAssignSeat("s4", "stu-2", out _);

        var studentBytes = await harness.Facade.ExportSeatingPlanBytesAsync(workspace, layout,
            new ExportOptions { Format = ExportFormat.Excel, IncludeMetadata = true },
            TestContext.Current.CancellationToken);
        var teacherOptions = new ExportOptions { Format = ExportFormat.Excel, IncludeMetadata = true, Perspective = LayoutPerspective.TeacherView };
        var teacherBytes = await harness.Facade.ExportSeatingPlanBytesAsync(workspace, layout, teacherOptions,
            TestContext.Current.CancellationToken);

        var reader = new XlsxSeatingResultReader();
        var studentPlan = await harness.Facade.PrepareSeatingResultAsync(
            reader.Read(studentBytes), TestContext.Current.CancellationToken);
        var teacherPlan = await harness.Facade.PrepareSeatingResultAsync(
            reader.Read(teacherBytes), TestContext.Current.CancellationToken);

        teacherPlan.Assignments.Should().BeEquivalentTo(studentPlan.Assignments);
        teacherPlan.Assignments.Should().Contain("s1", "stu-1").And.Contain("s4", "stu-2");
    }

    [Fact]
    public async Task Prepare_DuplicateNamesWithMark_AssignsMarkedOnly()
    {
        var harness = CreateHarness();
        var students = new List<Student>
        {
            new() { Id = "stu-1", Name = "张三" },
            new() { Id = "stu-2", Name = "张三" },
            new() { Id = "stu-3", Name = "张三" }
        };
        var payload = CreatePayload(students, marks: ["stu-1", "stu-2"]);
        var parse = CreateParse(payload,
            new GridCellText(1, 1, "s1", "张三", 0),
            new GridCellText(1, 2, "s2", "张三", 1));

        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        plan.Assignments.Should().HaveCount(2);
        plan.Assignments["s1"].Should().Be("stu-1");
        plan.Assignments["s2"].Should().Be("stu-2");
    }

    [Fact]
    public async Task Prepare_DuplicateNames_WithoutMark_LeavesBothUnassigned()
    {
        var harness = CreateHarness();
        var students = new List<Student>
        {
            new() { Id = "stu-1", Name = "张三" },
            new() { Id = "stu-2", Name = "张三" }
        };
        var payload = CreatePayload(students);
        var parse = CreateParse(payload,
            new GridCellText(1, 1, "s1", "张三", null),
            new GridCellText(1, 2, "s2", "未分配", null));

        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        plan.Assignments.Should().BeEmpty();
        plan.Issues.Should().ContainSingle(i => i.Kind == SeatingResultIssueKind.AmbiguousName);
    }

    [Fact]
    public async Task Prepare_UnknownName_ReportsUnknownText()
    {
        var harness = CreateHarness();
        var parse = CreateParse(CreatePayload(),
            new GridCellText(1, 1, "s1", "不存在的名字", null),
            new GridCellText(1, 2, "s2", "李四", null));

        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        plan.Assignments.Should().ContainSingle().Which.Key.Should().Be("s2");
        plan.Issues.Should().ContainSingle(i => i.Kind == SeatingResultIssueKind.UnknownText && i.SeatId == "s1");
    }

    [Fact]
    public async Task Prepare_SameStudentTwice_KeepsFirstSeatAndReportsDuplicate()
    {
        var harness = CreateHarness();
        var parse = CreateParse(CreatePayload(),
            new GridCellText(1, 1, "s1", "张三", null),
            new GridCellText(1, 2, "s2", "张三", null));

        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        plan.Assignments.Should().ContainSingle().Which.Key.Should().Be("s1");
        plan.Issues.Should().ContainSingle(i => i.Kind == SeatingResultIssueKind.DuplicateSeat && i.SeatId == "s2");
    }

    [Fact]
    public async Task Prepare_EmptyGrid_ProducesNoAssignments()
    {
        var harness = CreateHarness();
        var plan = await harness.Facade.PrepareSeatingResultAsync(
            new SeatingResultParse { Status = SeatingResultStatus.Ok, Payload = CreatePayload(), CellTexts = [] },
            TestContext.Current.CancellationToken);

        plan.Assignments.Should().BeEmpty();
        plan.SeatCount.Should().Be(0);
    }

    [Fact]
    public async Task Commit_Temporary_WritesNoFiles()
    {
        var harness = CreateHarness();
        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        var commit = await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Temporary, TestContext.Current.CancellationToken);

        commit.IsTemporary.Should().BeTrue();
        commit.VenueWritten.Should().BeFalse();
        commit.RosterWritten.Should().BeFalse();
        await harness.VenueRepo.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<ClassroomLayoutDefinition>(), Arg.Any<CancellationToken>());
        await harness.DatasetRepo.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<List<Student>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        harness.Snapshots.Should().BeEmpty();
        (await harness.Facade.GetCurrentWorkspaceAsync(TestContext.Current.CancellationToken)).Should().NotBeNull();
    }

    [Fact]
    public async Task Commit_Import_WritesMissingVenueAndRoster_ThenSnapshot()
    {
        var harness = CreateHarness();
        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        var commit = await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Import, TestContext.Current.CancellationToken);

        commit.VenueWritten.Should().BeTrue();
        commit.RosterWritten.Should().BeTrue();
        commit.SnapshotId.Should().NotBeNullOrEmpty();
        await harness.VenueRepo.Received(1).SaveAsync("v1", Arg.Any<ClassroomLayoutDefinition>(), Arg.Any<CancellationToken>());
        await harness.DatasetRepo.Received(1).SaveAsync("d1", "一班", Arg.Any<List<Student>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        harness.Snapshots.Should().ContainSingle();
        harness.Snapshots[0].Metadata.Should().ContainKey("importedFrom");
    }

    [Fact]
    public async Task Commit_Import_VenueHashMismatch_DoesNotOverwriteAndSnapshotUsesPayloadHash()
    {
        var harness = CreateHarness();
        harness.VenueRepo.GetContentHashAsync("v1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("different-hash"));

        var payload = CreatePayload();
        var parse = CreateParse(payload, new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        var commit = await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Import, TestContext.Current.CancellationToken);

        plan.VenueWrite.Should().Be(SeatingVenueWrite.Conflict);
        await harness.VenueRepo.DidNotReceive().SaveAsync("v1", Arg.Any<ClassroomLayoutDefinition>(), Arg.Any<CancellationToken>());
        commit.Issues.Should().Contain(i => i.Kind == SeatingResultIssueKind.VenueConflict);
        harness.Snapshots.Should().ContainSingle();
        harness.Snapshots[0].Metadata["venueHash"].Should().Be(payload.Venue.ContentHash);
    }

    [Fact]
    public async Task Commit_Import_VenueWriteFails_KeepsExistingFileAndThrowsReadableError()
    {
        var harness = CreateHarness();
        harness.VenueRepo.SaveAsync(Arg.Any<string>(), Arg.Any<ClassroomLayoutDefinition>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("只读")));

        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        var act = async () => await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Import, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*会场*");
        harness.Snapshots.Should().BeEmpty();
    }

    [Fact]
    public async Task Commit_Import_RosterHashMismatch_WritesCopyWithNewIdAndSuffix()
    {
        var harness = CreateHarness();
        harness.DatasetRepo.LoadAsync("d1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<List<Student>?>([new Student { Id = "other", Name = "别人" }]));

        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);

        var commit = await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Import, TestContext.Current.CancellationToken);

        plan.RosterWrite.Should().Be(SeatingRosterWrite.Copy);
        commit.DatasetId.Should().NotBe("d1");
        commit.DatasetName.Should().EndWith("(导入)");
        await harness.DatasetRepo.Received(1).SaveAsync(
            Arg.Is<string>(id => id != "d1"),
            Arg.Is<string>(n => n.EndsWith("(导入)")),
            Arg.Any<List<Student>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateSnapshotAsync_EmbedsVenueFileFromCurrentLayout()
    {
        var harness = CreateHarness();
        harness.VenueRepo.GetRawVenueFileAsync("v1", Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));

        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);
        await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Temporary, TestContext.Current.CancellationToken);

        var snapshot = await harness.Facade.CreateSnapshotAsync("手动保存", TestContext.Current.CancellationToken);

        snapshot.Should().NotBeNull();
        snapshot!.Metadata.Should().ContainKey("venueFile");
        snapshot.Metadata["venueHash"].Should().Be(parse.Payload!.Venue.ContentHash);
    }

    [Fact]
    public async Task SaveImportedResultAsync_AfterTemporary_WritesFilesAndSnapshot()
    {
        var harness = CreateHarness();
        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);
        await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Temporary, TestContext.Current.CancellationToken);

        var commit = await harness.Facade.SaveImportedResultAsync(TestContext.Current.CancellationToken);

        commit.Should().NotBeNull();
        commit!.IsTemporary.Should().BeFalse();
        commit.VenueWritten.Should().BeTrue();
        harness.Snapshots.Should().ContainSingle();
    }

    [Fact]
    public async Task Prepare_TeacherViewExport_WithLeftDoor_AssignsSameSeats()
    {
        // 单侧门（左门）会让教师视角把门列换到右侧：读取端的列偏移必须跟着换，否则整列错位
        var harness = CreateHarness();
        var layout = CreateLayout(rows: 2, columns: 2);
        if (layout.Metadata is GridLayoutMetadata meta)
        {
            meta.OriginX = 200;
            meta.OriginY = 100;
            meta.VerticalSpacing = 40;
        }
        layout.Obstacles.Add(new Obstacle { X = 100, Y = 130, Width = 36, Height = 24, Type = "Door" });

        var workspace = new SeatingWorkspace(
            [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "李四" }],
            layout.Seats);
        workspace.TryAssignSeat("s1", "stu-1", out _);
        workspace.TryAssignSeat("s4", "stu-2", out _);

        var studentBytes = await harness.Facade.ExportSeatingPlanBytesAsync(workspace, layout,
            new ExportOptions { Format = ExportFormat.Excel, IncludeMetadata = true },
            TestContext.Current.CancellationToken);
        var teacherOptions = new ExportOptions { Format = ExportFormat.Excel, IncludeMetadata = true, Perspective = LayoutPerspective.TeacherView };
        var teacherBytes = await harness.Facade.ExportSeatingPlanBytesAsync(workspace, layout, teacherOptions,
            TestContext.Current.CancellationToken);

        var reader = new XlsxSeatingResultReader();
        var studentPlan = await harness.Facade.PrepareSeatingResultAsync(
            reader.Read(studentBytes), TestContext.Current.CancellationToken);
        var teacherPlan = await harness.Facade.PrepareSeatingResultAsync(
            reader.Read(teacherBytes), TestContext.Current.CancellationToken);

        teacherPlan.Assignments.Should().BeEquivalentTo(studentPlan.Assignments);
        teacherPlan.Assignments.Should().Contain("s1", "stu-1").And.Contain("s4", "stu-2");
        teacherPlan.Issues.Should().NotContain(i => i.Kind == SeatingResultIssueKind.UnknownText);
    }

    [Fact]
    public async Task ExportThenPrepare_DuplicateNamesWithInvisibleChars_StillAssignsBoth()
    {
        // 导出端与导入端的重名口径必须一致：带零宽字符的姓名归一化后是同一人
        var harness = CreateHarness();
        var layout = CreateLayout();
        var workspace = new SeatingWorkspace(
            [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "张三\u200B" }],
            layout.Seats);
        workspace.TryAssignSeat("s1", "stu-1", out _);
        workspace.TryAssignSeat("s2", "stu-2", out _);

        var bytes = await harness.Facade.ExportSeatingPlanBytesAsync(workspace, layout,
            new ExportOptions { Format = ExportFormat.Excel, IncludeMetadata = true },
            TestContext.Current.CancellationToken);
        var plan = await harness.Facade.PrepareSeatingResultAsync(
            new XlsxSeatingResultReader().Read(bytes), TestContext.Current.CancellationToken);

        plan.Assignments.Should().Contain("s1", "stu-1").And.Contain("s2", "stu-2");
        plan.Issues.Should().NotContain(i => i.Kind == SeatingResultIssueKind.AmbiguousName);
    }

    [Fact]
    public async Task SaveImportedResultAsync_KeepsManualEditsOnCurrentWorkspace()
    {
        // 临时导入 → 在工作台里手工挪动学生 → 保存：快照必须记录挪动后的结果，而不是 xlsx 里的旧分配
        var harness = CreateHarness();
        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);
        await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Temporary, TestContext.Current.CancellationToken);

        var workspace = await harness.Facade.GetCurrentWorkspaceAsync(TestContext.Current.CancellationToken);
        workspace!.ApplySnapshotAssignments(new Dictionary<string, string> { ["s2"] = "stu-1" });

        var commit = await harness.Facade.SaveImportedResultAsync(TestContext.Current.CancellationToken);

        commit.Should().NotBeNull();
        harness.Snapshots.Should().ContainSingle();
        harness.Snapshots[0].SeatAssignments.Should().Contain("s2", "stu-1").And.NotContainKey("s1");
    }

    [Fact]
    public async Task SaveImportedResultAsync_VenueConflictAsNew_WritesNewVenueAndSnapshotPointsToIt()
    {
        var harness = CreateHarness();
        harness.VenueRepo.GetContentHashAsync("v1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("different-hash"));

        var parse = CreateParse(CreatePayload(), new GridCellText(1, 1, "s1", "张三", null));
        var plan = await harness.Facade.PrepareSeatingResultAsync(parse, TestContext.Current.CancellationToken);
        await harness.Facade.CommitSeatingResultAsync(
            parse, plan, SeatingResultMode.Temporary, TestContext.Current.CancellationToken);

        var commit = await harness.Facade.SaveImportedResultAsync(
            TestContext.Current.CancellationToken, saveVenueAsNew: true);

        commit.Should().NotBeNull();
        commit!.VenueId.Should().NotBe("v1");
        commit.VenueWritten.Should().BeTrue();
        harness.Snapshots.Should().ContainSingle();
        harness.Snapshots[0].LayoutId.Should().Be(commit.VenueId);
    }
}
