using Avalonia.Headless.XUnit;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.ViewModels;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>门放置模式：进入/退出、与禁用座位拾取互斥、收尾路径与预览接入。</summary>
public class VenueDoorModeTests
{
    [AvaloniaFact]
    public async Task 门模式_进入后再次点击退出_无会场时不进入()
    {
        var h = await CreateLoadedAsync(GridLayout());
        var entered = 0;
        h.Vm.PreviewPickEntered += (_, _) => entered++;

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.IsPlacingDoors.Should().BeTrue();
        h.Vm.ShowPreviewDragHint.Should().BeFalse();
        entered.Should().Be(1);

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.IsPlacingDoors.Should().BeFalse();
        h.Vm.ShowPreviewDragHint.Should().BeTrue();
        entered.Should().Be(1, "退出模式不应触发进入事件");

        var unloaded = CreateUnloadedVm();
        unloaded.ToggleDoorPlacingCommand.Execute(null);
        unloaded.IsPlacingDoors.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 门模式_Freeform布局不进入()
    {
        var h = await CreateLoadedAsync(FreeformLayout());

        h.Vm.ToggleDoorPlacingCommand.Execute(null);

        h.Vm.IsPlacingDoors.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 模式互斥_进入门模式时提交禁用草稿_事件只在进入时触发()
    {
        var h = await CreateLoadedAsync(GridLayout());
        var entered = 0;
        h.Vm.PreviewPickEntered += (_, _) => entered++;

        h.Vm.ToggleDisabledSeatsPickingCommand.Execute(null);
        entered.Should().Be(1);
        h.Vm.OnPreviewSeatClicked(new SeatVisual("s", 0, 0, 10, 10, Row: 1, Column: 2));
        h.Vm.GridEmptyPositionsSpec.Should().Be("", "禁用草稿要等提交");

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.IsPickingDisabledSeats.Should().BeFalse();
        h.Vm.IsPlacingDoors.Should().BeTrue();
        h.Vm.GridEmptyPositionsSpec.Should().Be("1,2", "进入门模式前自动提交禁用草稿");
        entered.Should().Be(2);

        h.Vm.ToggleDisabledSeatsPickingCommand.Execute(null);
        h.Vm.IsPlacingDoors.Should().BeFalse("进入禁用模式时门模式结束");
        h.Vm.IsPickingDisabledSeats.Should().BeTrue();
        entered.Should().Be(3);

        h.Vm.ToggleDisabledSeatsPickingCommand.Execute(null);
        entered.Should().Be(3, "退出禁用模式不应触发进入事件");
    }

    [AvaloniaFact]
    public async Task 收尾_切换布局_保存_新建_离开都退出门模式()
    {
        var h = await CreateLoadedAsync(GridLayout());
        var entered = 0;
        h.Vm.PreviewPickEntered += (_, _) => entered++;

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.SelectedLayoutType = LayoutType.Polar;
        h.Vm.IsPlacingDoors.Should().BeFalse();
        entered.Should().Be(1);

        h.Vm.SelectedLayoutType = LayoutType.Grid;
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        await h.Vm.SaveVenueCommand.ExecuteAsync(null);
        h.Vm.IsPlacingDoors.Should().BeFalse();
        h.Saved.Should().ContainSingle();

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.NewVenueCommand.Execute(null);
        h.Vm.IsPlacingDoors.Should().BeFalse();

        var h2 = await CreateLoadedAsync(GridLayout());
        h2.Vm.ToggleDoorPlacingCommand.Execute(null);
        (await h2.Vm.CanLeaveAsync()).Should().BeTrue();
        h2.Vm.IsPlacingDoors.Should().BeFalse();
        entered.Should().Be(3, "只有两次显式进入会触发事件");
    }

    [AvaloniaFact]
    public async Task 收尾_切换会场时退出门模式()
    {
        var h = await CreateLoadedAsync(GridLayout());
        var otherLayout = GridLayout(id: "v2", name: "会场B");
        h.Facade.LoadVenueAsync("v2", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(otherLayout));

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.SelectedVenueItem = new VenueItem("v2", "会场B");
        await WaitUntilAsync(() => h.Vm.LayoutName == "会场B");

        h.Vm.IsPlacingDoors.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 模式切换_不改变会场脏状态()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.DirtyTracker.IsDirty.Should().BeFalse("刚加载完是干净基线");

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.DirtyTracker.IsDirty.Should().BeFalse();
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.DirtyTracker.IsDirty.Should().BeFalse();

        h.Vm.ToggleDisabledSeatsPickingCommand.Execute(null);
        h.Vm.DirtyTracker.IsDirty.Should().BeFalse();
        h.Vm.ToggleDisabledSeatsPickingCommand.Execute(null);
        h.Vm.DirtyTracker.IsDirty.Should().BeFalse("仅进入/退出选择模式不应让会场变脏");
    }

    [AvaloniaFact]
    public async Task 进入门模式_先刷新去抖窗口内的参数变化()
    {
        var h = await CreateLoadedAsync(GridLayout(rows: 3, columns: 3));
        h.Vm.GridRows = 4;
        h.Vm.PreviewSnapshot!.Seats.Should().HaveCount(9, "参数变化默认走 120ms 去抖");

        h.Vm.ToggleDoorPlacingCommand.Execute(null);

        h.Vm.PreviewSnapshot!.Seats.Should().HaveCount(12, "进入门模式先同步刷新预览与映射");
    }

    [AvaloniaFact]
    public async Task 门模式中布局参数变化_同步刷新预览_点击用最新映射()
    {
        var h = await CreateLoadedAsync(GridLayout(rows: 3, columns: 3));
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.GridRows = 4;
        h.Vm.PreviewSnapshot!.Seats.Should().HaveCount(12, "门模式中参数变化不走去抖");

        var click = PerimeterClick(h.Vm);
        h.Vm.OnPreviewBoardClicked(click);

        var overlay = h.Vm.PreviewSnapshot!.Overlays!
            .Single(o => o.IsDoor && o.Label == DoorName(1));
        (overlay.X + 18).Should().BeApproximately(click.X, 0.001);
        (overlay.Y + 12).Should().BeApproximately(click.Y, 0.001);
    }
}
