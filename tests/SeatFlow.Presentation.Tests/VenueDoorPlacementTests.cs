using Avalonia;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>门点击放置/删除的命中、夹边、同步重算与改名稳定性测试。</summary>
public class VenueDoorPlacementTests
{
    private static void AssertDoorOverlayCenteredAt(
        VenueConfigurationViewModel vm, string label, Point expectedBoardCenter)
    {
        var overlay = vm.PreviewSnapshot!.Overlays!
            .Single(o => o.IsDoor && o.Label == label);
        (overlay.X + 18).Should().BeApproximately(expectedBoardCenter.X, 0.001);
        (overlay.Y + 12).Should().BeApproximately(expectedBoardCenter.Y, 0.001);
    }

    [AvaloniaFact]
    public async Task 非门模式点击_不放置门()
    {
        var h = await CreateLoadedAsync(GridLayout());

        h.Vm.OnPreviewBoardClicked(BoardCenter(h.Vm));

        h.Vm.DoorItems.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Freeform布局_门点击不放置()
    {
        var h = await CreateLoadedAsync(FreeformLayout());
        h.Vm.IsPlacingDoors = true;

        h.Vm.OnPreviewBoardClicked(new Point(100, 100));

        h.Vm.DoorItems.Should().BeEmpty("Freeform 的门仍由坐标表维护");
    }

    [AvaloniaFact]
    public async Task 门模式_点击空白以点击点为门中心新增_再点击同一门删除()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var click = BoardCenter(h.Vm);

        h.Vm.OnPreviewBoardClicked(click);

        h.Vm.DoorItems.Should().ContainSingle();
        var door = h.Vm.DoorItems[0];
        door.Id.Should().NotBeNullOrWhiteSpace();
        door.Label.Should().NotBeNullOrWhiteSpace();
        AssertDoorOverlayCenteredAt(h.Vm, door.Label, click);
        h.Vm.IsPlacingDoors.Should().BeTrue("放置后保持门模式以便连续放置");

        h.Vm.OnPreviewBoardClicked(click);

        h.Vm.DoorItems.Should().BeEmpty("再次点击已放置的门应删除");
        h.Vm.IsPlacingDoors.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task 门模式_可连续放置两个门_分别点击删除()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var first = BoardCenter(h.Vm);
        var second = new Point(first.X - 80, first.Y);

        h.Vm.OnPreviewBoardClicked(first);
        h.Vm.OnPreviewBoardClicked(second);

        h.Vm.DoorItems.Should().HaveCount(2);
        AssertDoorOverlayCenteredAt(h.Vm, h.Vm.DoorItems[0].Label, first);
        AssertDoorOverlayCenteredAt(h.Vm, h.Vm.DoorItems[1].Label, second);

        h.Vm.OnPreviewBoardClicked(second);
        h.Vm.DoorItems.Should().ContainSingle();
        AssertDoorOverlayCenteredAt(h.Vm, h.Vm.DoorItems[0].Label, first);

        h.Vm.OnPreviewBoardClicked(first);
        h.Vm.DoorItems.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task 门模式_靠边点击_门被夹到内容边界内且完整可见()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var snapshotBefore = h.Vm.PreviewSnapshot!;

        h.Vm.OnPreviewBoardClicked(new Point(0, 0));

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        var snapshot = h.Vm.PreviewSnapshot!;
        var overlay = snapshot.Overlays!.Single(o => o.IsDoor && o.Label == door.Label);
        const double padding = SeatLayoutSnapshotNormalizer.ContentPadding;
        overlay.X.Should().BeApproximately(padding, 0.001);
        overlay.Y.Should().BeApproximately(padding, 0.001);
        (overlay.X + 36).Should().BeLessThanOrEqualTo(snapshot.BoardWidth - padding + 0.001);
        (overlay.Y + 24).Should().BeLessThanOrEqualTo(snapshot.BoardHeight - padding + 0.001);
        snapshot.BoardWidth.Should().Be(snapshotBefore.BoardWidth, "门夹在内容边界内，不应撑大板面");
        snapshot.BoardHeight.Should().Be(snapshotBefore.BoardHeight);
    }

    [AvaloniaFact]
    public async Task Polar会场_同样以点击为中心放置与删除()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.SelectedLayoutType = LayoutType.Polar;
        await WaitUntilAsync(() => h.Vm.PreviewSnapshot?.Seats.Any(s => s.Ring is not null) == true);
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var click = BoardCenter(h.Vm);

        h.Vm.OnPreviewBoardClicked(click);

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        AssertDoorOverlayCenteredAt(h.Vm, door.Label, click);

        h.Vm.OnPreviewBoardClicked(click);
        h.Vm.DoorItems.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task 列表删除远端门_立即重建预览_随后点击位置正确()
    {
        var farDoor = new Obstacle
        {
            Id = "far",
            X = 1200,
            Y = 800,
            Width = 36,
            Height = 24,
            Type = "Door",
        };
        var h = await CreateLoadedAsync(GridLayout(doors: [farDoor]));
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var oldBoardWidth = h.Vm.PreviewSnapshot!.BoardWidth;
        oldBoardWidth.Should().BeGreaterThan(1000, "远端门把内容包围盒撑大，测试才有意义");

        h.Vm.RemoveDoorCommand.Execute(h.Vm.DoorItems[0]);

        h.Vm.DoorItems.Should().BeEmpty();
        (h.Vm.PreviewSnapshot!.Overlays?.Any(o => o.IsDoor) ?? false)
            .Should().BeFalse("删除门后预览必须同步重建");
        h.Vm.PreviewSnapshot!.BoardWidth.Should().BeLessThan(oldBoardWidth);

        var click = BoardCenter(h.Vm);
        h.Vm.OnPreviewBoardClicked(click);

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        AssertDoorOverlayCenteredAt(h.Vm, door.Label, click);
    }

    [AvaloniaFact]
    public async Task 改名_门坐标与预览位置不变()
    {
        var h = await CreateLoadedAsync(GridLayout(doors: [Door("o1", label: "前门")]));
        var door = h.Vm.DoorItems[0];
        var beforeX = door.X;
        var beforeY = door.Y;
        var beforeOverlay = h.Vm.PreviewSnapshot!.Overlays!.Single(o => o.IsDoor);

        door.Label = "后门";
        await WaitUntilAsync(() => h.Vm.PreviewSnapshot?.Overlays?
            .Any(o => o.IsDoor && o.Label == "后门") == true);

        door.X.Should().Be(beforeX);
        door.Y.Should().Be(beforeY);
        var afterOverlay = h.Vm.PreviewSnapshot!.Overlays!.Single(o => o.IsDoor);
        afterOverlay.X.Should().Be(beforeOverlay.X);
        afterOverlay.Y.Should().Be(beforeOverlay.Y);
    }
}
