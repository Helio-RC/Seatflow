using Avalonia;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using SeatFlow.Core.DomainServices;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>门点击放置/删除的命中、座位区蒙版限制、板面外自动扩展、同步重算与改名稳定性测试。</summary>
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

        h.Vm.OnPreviewBoardClicked(PerimeterClick(h.Vm));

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
        var click = PerimeterClick(h.Vm);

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
    public async Task 门模式_点击座位区中间_不放置门()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var mask = h.Vm.PreviewDoorMask!;
        var center = new Point(
            mask.Bounds.X + (mask.Bounds.Width / 2),
            mask.Bounds.Y + (mask.Bounds.Height / 2));

        h.Vm.OnPreviewBoardClicked(center);

        h.Vm.DoorItems.Should().BeEmpty("座位区（含内部过道）位于蒙版内，禁止放置门");
        h.Vm.IsPlacingDoors.Should().BeTrue("拒绝放置不应退出或重置门模式");
    }

    [AvaloniaFact]
    public async Task 门模式_点击两排之间的过道_不放置门()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var seats = h.Vm.PreviewSnapshot!.Seats;
        var ordered = seats.OrderBy(s => s.Y).ThenBy(s => s.X).ToList();
        var firstRowTop = ordered[0].Y;
        var firstRow = ordered.Where(s => Math.Abs(s.Y - firstRowTop) < 0.5).OrderBy(s => s.X).ToList();
        var nextRowTop = ordered.Where(s => s.Y > firstRowTop + 0.5).Min(s => s.Y);
        var aisle = new Point(
            firstRow[0].X + (firstRow[0].Width / 2),
            ((firstRow[0].Y + firstRow[0].Height) + nextRowTop) / 2);
        h.Vm.PreviewDoorMask!.Contains(aisle).Should().BeTrue("两排之间的过道在座位区蒙版内");

        h.Vm.OnPreviewBoardClicked(aisle);

        h.Vm.DoorItems.Should().BeEmpty("过道位于布局中间，禁止放置门");
    }

    [AvaloniaFact]
    public async Task 门模式_点击蒙版内已有门_仍可删除()
    {
        var layout = GridLayout(rows: 3, columns: 3);
        var meta = (GridLayoutMetadata)layout.Metadata;
        var seatCenter = SeatGeometryHelper.GetPosition(new GridSeat { Row = 2, Column = 2 }, meta);
        layout.Obstacles.Add(Door("o1", x: seatCenter.X - 18, y: seatCenter.Y - 12));
        var h = await CreateLoadedAsync(layout);
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var overlay = h.Vm.PreviewSnapshot!.Overlays!.Single(o => o.IsDoor);
        var center = new Point(overlay.X + 18, overlay.Y + 12);
        h.Vm.PreviewDoorMask!.Contains(center).Should().BeTrue("测试门应位于座位区蒙版内");

        h.Vm.OnPreviewBoardClicked(center);

        h.Vm.DoorItems.Should().BeEmpty("蒙版只禁止新增，蒙版内已有门仍可点击删除");
    }

    [AvaloniaFact]
    public async Task 门模式_可连续放置两个门_分别点击删除()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var first = PerimeterClick(h.Vm);
        var second = new Point(first.X + 80, first.Y);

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
    public async Task 门模式_点击板面外右侧_不夹回边界且自动扩展板面()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var before = h.Vm.PreviewSnapshot!;
        var click = new Point(before.BoardWidth + 8, before.BoardHeight / 2);

        h.Vm.OnPreviewBoardClicked(click);

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        var snapshot = h.Vm.PreviewSnapshot!;
        snapshot.BoardWidth.Should().BeGreaterThan(before.BoardWidth, "点击板面外的门应撑大预览板面，而不是被夹回边界内");
        snapshot.BoardHeight.Should().BeApproximately(before.BoardHeight, 0.001, "仅在右侧扩展，高度不应变化");
        AssertDoorOverlayCenteredAt(h.Vm, door.Label, click);

        var overlay = snapshot.Overlays!.Single(o => o.IsDoor && o.Label == door.Label);
        const double padding = SeatLayoutSnapshotNormalizer.ContentPadding;
        overlay.X.Should().BeGreaterThan(before.BoardWidth - padding, "门应落在原内容边界之外");
        (overlay.X + 36).Should().BeLessThanOrEqualTo(snapshot.BoardWidth - padding + 0.001, "扩展后的板面仍保留内容留白");
        (overlay.Y + 24).Should().BeLessThanOrEqualTo(snapshot.BoardHeight - padding + 0.001);

        h.Vm.OnPreviewBoardClicked(click);

        h.Vm.DoorItems.Should().BeEmpty("点击刚放下的外扩门仍可删除");
        h.Vm.PreviewSnapshot!.BoardWidth.Should().BeApproximately(before.BoardWidth, 0.001, "删除外扩门后板面自动收回");
        h.Vm.PreviewSnapshot!.BoardHeight.Should().BeApproximately(before.BoardHeight, 0.001);
    }

    [AvaloniaFact]
    public async Task 门模式_点击左上板面外_板面向左上扩展且门完整可见()
    {
        var h = await CreateLoadedAsync(GridLayout(rows: 6, columns: 8));
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var before = h.Vm.PreviewSnapshot!;

        h.Vm.OnPreviewBoardClicked(new Point(-40, -30));

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        var snapshot = h.Vm.PreviewSnapshot!;
        snapshot.BoardWidth.Should().BeGreaterThan(before.BoardWidth, "向左扩展");
        snapshot.BoardHeight.Should().BeGreaterThan(before.BoardHeight, "向上扩展");

        const double padding = SeatLayoutSnapshotNormalizer.ContentPadding;
        var overlay = snapshot.Overlays!.Single(o => o.IsDoor && o.Label == door.Label);
        overlay.X.Should().BeApproximately(padding, 0.001, "新门成为最左内容，板面为它留出内容边距");
        overlay.Y.Should().BeApproximately(padding, 0.001);

        h.Vm.OnPreviewBoardClicked(new Point(padding + 18, padding + 12));

        h.Vm.DoorItems.Should().BeEmpty();
        h.Vm.PreviewSnapshot!.BoardWidth.Should().BeApproximately(before.BoardWidth, 0.001);
        h.Vm.PreviewSnapshot!.BoardHeight.Should().BeApproximately(before.BoardHeight, 0.001);
    }

    [AvaloniaFact]
    public async Task Polar会场_同样以点击为中心放置与删除()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.SelectedLayoutType = LayoutType.Polar;
        await WaitUntilAsync(() => h.Vm.PreviewSnapshot?.Seats.Any(s => s.Ring is not null) == true);
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var click = PerimeterClick(h.Vm);

        h.Vm.OnPreviewBoardClicked(click);

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        AssertDoorOverlayCenteredAt(h.Vm, door.Label, click);

        h.Vm.OnPreviewBoardClicked(click);
        h.Vm.DoorItems.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Polar会场_点击板面外_同样自动扩展板面()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.SelectedLayoutType = LayoutType.Polar;
        await WaitUntilAsync(() => h.Vm.PreviewSnapshot?.Seats.Any(s => s.Ring is not null) == true);
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var before = h.Vm.PreviewSnapshot!;
        var click = new Point(before.BoardWidth + 8, before.BoardHeight / 2);

        h.Vm.OnPreviewBoardClicked(click);

        var door = h.Vm.DoorItems.Should().ContainSingle().Subject;
        h.Vm.PreviewSnapshot!.BoardWidth.Should().BeGreaterThan(before.BoardWidth);
        AssertDoorOverlayCenteredAt(h.Vm, door.Label, click);

        h.Vm.OnPreviewBoardClicked(click);

        h.Vm.DoorItems.Should().BeEmpty();
        h.Vm.PreviewSnapshot!.BoardWidth.Should().BeApproximately(before.BoardWidth, 0.001);
    }

    [AvaloniaFact]
    public async Task Polar会场_点击圆盘蒙版内_不放置门()
    {
        var h = await CreateLoadedAsync(GridLayout());
        h.Vm.SelectedLayoutType = LayoutType.Polar;
        await WaitUntilAsync(() => h.Vm.PreviewSnapshot?.Seats.Any(s => s.Ring is not null) == true);
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        var mask = h.Vm.PreviewDoorMask!;
        mask.Shape.Should().Be(DoorPlacementMaskShape.Circle);
        var center = new Point(
            mask.Bounds.X + (mask.Bounds.Width / 2),
            mask.Bounds.Y + (mask.Bounds.Height / 2));

        h.Vm.OnPreviewBoardClicked(center);

        h.Vm.DoorItems.Should().BeEmpty("圆心及环内区域禁止放置门");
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

        var click = PerimeterClick(h.Vm);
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
