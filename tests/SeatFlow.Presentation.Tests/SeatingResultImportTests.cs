using Avalonia.Headless.XUnit;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Workspace;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 工作台「导入结果」：三选弹窗、临时项注入、未保存拦截、下拉不加载临时会场、刷新保值。
/// </summary>
public class SeatingResultImportTests
{
    private const string VenueId = "v1";
    private const string DatasetId = "d1";

    private static ClassroomLayoutDefinition CreateLayout() => new()
    {
        Id = VenueId,
        Name = "教室",
        LayoutType = LayoutType.Grid,
        Metadata = new GridLayoutMetadata { Rows = 1, Columns = 2, HasPodium = false },
        Seats = [new GridSeat { Id = "s1", Row = 1, Column = 1 }, new GridSeat { Id = "s2", Row = 1, Column = 2 }]
    };

    private static SeatingRecoveryPayload CreatePayload() => new()
    {
        Venue = new RecoveryVenue { Id = VenueId, Name = "教室", ContentHash = "h", File = new VenueFile { VenueId = VenueId, Layout = CreateLayout() } },
        Roster = new RecoveryRoster { Id = DatasetId, Name = "一班", StudentsHash = "s", File = new RosterFile { Description = "一班", Students = [new Student { Id = "stu-1", Name = "张三" }] } },
        Grid = new RecoveryGrid
        {
            RowCount = 1,
            ColCount = 2,
            Cells =
            [
                new RecoveryGridCell { R = 1, C = 1, Kind = RecoveryGridCellKinds.Seat, SeatId = "s1" },
                new RecoveryGridCell { R = 1, C = 2, Kind = RecoveryGridCellKinds.Seat, SeatId = "s2" }
            ]
        }
    };

    private static SeatingResultParse OkParse() => new()
    {
        Status = SeatingResultStatus.Ok,
        Payload = CreatePayload(),
        CellTexts = [new GridCellText(1, 1, "s1", "张三", null)],
        PayloadSha256 = "sha"
    };

    private static SeatingResultPlan CreatePlan() => new()
    {
        Assignments = new() { ["s1"] = "stu-1" },
        SeatCount = 2,
        ExpectedCount = 1
    };

    private static SeatingResultCommit CreateCommit(bool temporary) => new()
    {
        VenueId = VenueId,
        VenueName = "教室",
        DatasetId = DatasetId,
        DatasetName = "一班",
        VenueWritten = !temporary,
        RosterWritten = !temporary,
        SnapshotId = temporary ? null : "snap-1",
        Mode = temporary ? SeatingResultMode.Temporary : SeatingResultMode.Import
    };

    private sealed record Harness(
        SeatingArrangementViewModel Vm,
        IApplicationFacade Facade,
        IFileService FileService,
        IDialogService Dialog);

    private static Harness CreateHarness(
        SeatingResultParse? parse = null,
        SeatingResultCommit? commit = null,
        List<VenueSummary>? venues = null)
    {
        var facade = Substitute.For<IApplicationFacade>();
        var fileService = Substitute.For<IFileService>();
        var dialog = Substitute.For<IDialogService>();

        var layout = CreateLayout();
        var workspace = new SeatingWorkspace([new Student { Id = "stu-1", Name = "张三" }], layout.Seats);
        workspace.TryAssignSeat("s1", "stu-1", out _);

        facade.ParseSeatingResultAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(parse ?? OkParse()));
        facade.PrepareSeatingResultAsync(Arg.Any<SeatingResultParse>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreatePlan()));
        facade.CommitSeatingResultAsync(
                Arg.Any<SeatingResultParse>(), Arg.Any<SeatingResultPlan>(),
                Arg.Any<SeatingResultMode>(), Arg.Any<CancellationToken>(), Arg.Any<string?>())
            .Returns(Task.FromResult(commit ?? CreateCommit(true)));
        facade.GetCurrentWorkspaceAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingWorkspace?>(workspace));
        facade.GetCurrentLayoutAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(layout));
        // 临时修改场景：本机会场/名单都不存在（磁盘上没有），列表为空
        facade.ListVenueSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VenueSummary>>(venues ?? []));
        facade.ListStudentDatasetsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([]));
        facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new AppSettings()));
        facade.GetStrategiesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new List<StrategyDisplayInfo>()));
        facade.LoadVenueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(layout));

        fileService.OpenFileBytesAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<global::Avalonia.Platform.Storage.FilePickerFileType>>())
            .Returns(Task.FromResult<PickedFile?>(new PickedFile("result.xlsx", [1, 2, 3])));
        dialog.ShowConfirmAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromResult(true));

        var vm = new SeatingArrangementViewModel(
            facade,
            fileService,
            Substitute.For<IArrangementCounterService>(),
            new ShellLayoutService(),
            new WelcomeCardViewModel(NullDialogService.Instance),
            Substitute.For<IServiceProvider>(),
            dialog);

        return new Harness(vm, facade, fileService, dialog);
    }

    [AvaloniaFact]
    public async Task 导入结果_临时修改_不写文件并注入临时会场项()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));

        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        await harness.Facade.Received(1).CommitSeatingResultAsync(
            Arg.Any<SeatingResultParse>(), Arg.Any<SeatingResultPlan>(),
            SeatingResultMode.Temporary, Arg.Any<CancellationToken>(), Arg.Any<string?>());

        harness.Vm.VenueItems.Should().Contain(v => v.Id == VenueId && v.Name.EndsWith("（临时）"));
        harness.Vm.SelectedVenue!.Id.Should().Be(VenueId);
        harness.Vm.HasUnsavedChanges.Should().BeTrue();
        harness.Vm.IsTemporaryResult.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task 导入结果_非SeatFlow文件_拒绝并提示()
    {
        var harness = CreateHarness(parse: SeatingResultParse.Fail(SeatingResultStatus.NotSeatFlow));

        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        await harness.Dialog.Received(1).ShowErrorAsync(Arg.Any<string>(),
            Arg.Is<string>(m => m.Contains("座位表文件")));
        await harness.Facade.DidNotReceive().PrepareSeatingResultAsync(Arg.Any<SeatingResultParse>(), Arg.Any<CancellationToken>());
        harness.Vm.IsTemporaryResult.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 导入结果_有未保存改动_先走三键拦截()
    {
        var harness = CreateHarness();
        // 第一次：临时修改 → 工作区未保存
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);
        harness.Vm.HasUnsavedChanges.Should().BeTrue();

        // 第二次：未保存改动 → 三键拦截（选「取消」）
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(2));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        await harness.FileService.Received(1).OpenFileBytesAsync(
            Arg.Any<string>(), Arg.Any<IReadOnlyList<global::Avalonia.Platform.Storage.FilePickerFileType>>());
    }

    [AvaloniaFact]
    public async Task 导入结果_下拉选择临时会场_不触发LoadVenue()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        harness.Vm.SelectedVenue = harness.Vm.VenueItems.First(v => v.Id == VenueId);

        await harness.Facade.DidNotReceive().LoadVenueAsync(VenueId, Arg.Any<CancellationToken>());
    }

    [AvaloniaFact]
    public async Task 刷新会场摘要_保留临时项()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        await harness.Vm.OnEnterAsync(CancellationToken.None);

        harness.Vm.VenueItems.Should().Contain(v => v.Id == VenueId && v.Name.EndsWith("（临时）"));
        harness.Vm.SelectedVenue!.Id.Should().Be(VenueId);
    }

    [AvaloniaFact]
    public async Task 导入数据_模式为正式导入_不算临时结果且保存走快照接口()
    {
        // commit 带 SnapshotId（导入数据模式）→ IsTemporaryResult 必须为 false，
        // 再点「保存」应走 CreateSnapshotAsync，而不是再补写一次导入
        var harness = CreateHarness(commit: CreateCommit(temporary: false));
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(1));

        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        harness.Vm.IsTemporaryResult.Should().BeFalse();
        harness.Vm.HasUnsavedChanges.Should().BeFalse();
        await harness.Facade.DidNotReceive().SaveImportedResultAsync(
            Arg.Any<CancellationToken>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<string>());
    }

    [AvaloniaFact]
    public async Task 导入结果_先弹提示再开文件选择()
    {
        var harness = CreateHarness();

        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        Received.InOrder(() =>
        {
            harness.Dialog.ShowConfirmAsync(Arg.Any<string>(),
                Arg.Is<string>(m => m.Contains("座位表文件")));
            harness.FileService.OpenFileBytesAsync(Arg.Any<string>(),
                Arg.Any<IReadOnlyList<global::Avalonia.Platform.Storage.FilePickerFileType>>());
        });
    }

    [AvaloniaFact]
    public async Task 导入结果_提示弹窗取消_不打开文件选择()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowConfirmAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromResult(false));

        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        await harness.FileService.DidNotReceive().OpenFileBytesAsync(
            Arg.Any<string>(), Arg.Any<IReadOnlyList<global::Avalonia.Platform.Storage.FilePickerFileType>>());
    }

    [AvaloniaFact]
    public async Task 导入结果_未保存拦截使用精简三键()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(2));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        await harness.Dialog.Received(1).ShowMultiOptionAsync(
            Arg.Any<string>(), Arg.Any<string>(),
            Resources.Seating_Save, Resources.Seating_Discard, Resources.Common_Cancel);
        Resources.Seating_Save.Should().Be("保存");
        Resources.Seating_Discard.Should().Be("丢弃");
    }

    [AvaloniaFact]
    public async Task 丢弃未保存改动后_工作区回到初始态()
    {
        var harness = CreateHarness();
        // 先临时导入，制造"未保存改动"
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);
        harness.Vm.HasGenerated.Should().BeTrue();

        // 再点导入 → 入口提示确定 → 三键选「丢弃」→ 文件选择取消（不再导入）
        harness.Dialog.ShowConfirmAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromResult(true));
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(1));
        harness.FileService.OpenFileBytesAsync(Arg.Any<string>(),
                Arg.Any<IReadOnlyList<global::Avalonia.Platform.Storage.FilePickerFileType>>())
            .Returns(Task.FromResult<PickedFile?>(null));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        harness.Vm.HasGenerated.Should().BeFalse();
        harness.Vm.SeatItems.Should().BeEmpty();
        harness.Vm.HasUnsavedChanges.Should().BeFalse();
        harness.Vm.IsTemporaryResult.Should().BeFalse();
        harness.Vm.AssignedSeats.Should().Be(0);
        harness.Facade.Received().ClearWorkspace();
    }

    [AvaloniaFact]
    public async Task 丢弃后切换页面再回来_仍是初始态()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        // 丢弃（入口提示确定 → 三键丢弃 → 文件选择取消）
        harness.Dialog.ShowConfirmAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromResult(true));
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(1));
        harness.FileService.OpenFileBytesAsync(Arg.Any<string>(),
                Arg.Any<IReadOnlyList<global::Avalonia.Platform.Storage.FilePickerFileType>>())
            .Returns(Task.FromResult<PickedFile?>(null));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);

        // 切页离开 → 再回来：门面里已无工作区
        harness.Facade.GetCurrentWorkspaceAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingWorkspace?>(null));
        await harness.Vm.OnEnterAsync(CancellationToken.None);

        harness.Vm.HasGenerated.Should().BeFalse();
        harness.Vm.SeatItems.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task 离开时选择丢弃_回到页面为空()
    {
        var harness = CreateHarness();
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(0));
        await harness.Vm.ImportResultCommand.ExecuteAsync(null);
        harness.Vm.HasUnsavedChanges.Should().BeTrue();

        // CanLeaveAsync → 选「丢弃」
        harness.Dialog.ShowMultiOptionAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(Task.FromResult<int?>(1));
        (await harness.Vm.CanLeaveAsync()).Should().BeTrue();

        harness.Facade.GetCurrentWorkspaceAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SeatingWorkspace?>(null));
        await harness.Vm.OnEnterAsync(CancellationToken.None);

        harness.Vm.HasGenerated.Should().BeFalse();
        harness.Vm.SeatItems.Should().BeEmpty();
        harness.Vm.HasUnsavedChanges.Should().BeFalse();
    }
}
