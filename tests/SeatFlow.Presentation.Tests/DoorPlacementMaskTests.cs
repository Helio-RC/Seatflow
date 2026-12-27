using Avalonia;
using FluentAssertions;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Services;

namespace SeatFlow.Presentation.Tests;

/// <summary>门模式座位区蒙版几何：Grid 矩形 / Polar 圆盘、边界判定与空布局。</summary>
public class DoorPlacementMaskTests
{
    [Fact]
    public void Grid蒙版_覆盖全部座位包围盒()
    {
        var snapshot = new SeatLayoutSnapshot(
            [
                new SeatVisual("a", 10, 20, 40, 23),
                new SeatVisual("b", 100, 200, 40, 23),
            ],
            200,
            300);

        var mask = DoorPlacementMask.FromGridSeats(snapshot)!;

        mask.Shape.Should().Be(DoorPlacementMaskShape.Rectangle);
        mask.Bounds.Should().Be(new Rect(10, 20, 130, 203));
        mask.Contains(new Point(60, 100)).Should().BeTrue();
        mask.Contains(new Point(9, 100)).Should().BeFalse("座位区左侧之外允许放门");
        mask.Contains(new Point(141, 100)).Should().BeFalse("座位区右侧之外允许放门");
    }

    [Fact]
    public void Polar蒙版_以圆心为圆盘覆盖全部座位_四角不算座位区()
    {
        var center = new Point(300, 200);
        var snapshot = new SeatLayoutSnapshot(
            [
                new SeatVisual("inner", 250 - 7, 200 - 7, 14, 14),
                new SeatVisual("right", 420 - 7, 200 - 7, 14, 14),
                new SeatVisual("left", 180 - 7, 200 - 7, 14, 14),
                new SeatVisual("top", 300 - 7, 80 - 7, 14, 14),
                new SeatVisual("bottom", 300 - 7, 320 - 7, 14, 14),
            ],
            700,
            500);

        var mask = DoorPlacementMask.FromPolarSeats(snapshot, center)!;

        mask.Shape.Should().Be(DoorPlacementMaskShape.Circle);
        mask.ClipBounds.Should().Be(new Rect(173, 73, 254, 254), "Polar 圆盘按座位/讲台内容包围矩形裁剪");
        (mask.Bounds.X + (mask.Bounds.Width / 2)).Should().BeApproximately(center.X, 0.001);
        (mask.Bounds.Y + (mask.Bounds.Height / 2)).Should().BeApproximately(center.Y, 0.001);
        mask.Bounds.Width.Should().BeApproximately(mask.Bounds.Height, 0.001);
        mask.Contains(center).Should().BeTrue("圆心也在座位区蒙版内");
        mask.Contains(new Point(420, 200)).Should().BeTrue("最外圈座位在蒙版内");
        mask.Contains(new Point(mask.Bounds.X + 1, mask.Bounds.Y + 1)).Should().BeFalse("圆盘外接矩形四角不属于座位区");
    }

    [Fact]
    public void Polar蒙版_圆盘超出内容包围盒的部分被裁剪()
    {
        var center = new Point(100, 100);
        var snapshot = new SeatLayoutSnapshot(
            [
                new SeatVisual("a", 150, 93, 14, 14),
                new SeatVisual("b", 250, 93, 14, 14),
            ],
            400,
            300);

        var mask = DoorPlacementMask.FromPolarSeats(snapshot, center)!;

        mask.Bounds.X.Should().BeLessThan(0, "圆盘外接矩形会超出内容区，需要裁剪");
        mask.ClipBounds.Should().Be(new Rect(150, 93, 114, 14));
        mask.Contains(new Point(100, 100)).Should().BeFalse("圆盘在座位区外的部分不允许被当成中间区域");
        mask.Contains(new Point(157, 100)).Should().BeTrue("座位区内且圆盘内的点仍禁止放门");
    }

    [Fact]
    public void Polar蒙版_裁剪范围包含讲台等非门覆盖物()
    {
        var center = new Point(100, 100);
        var snapshot = new SeatLayoutSnapshot(
            [
                new SeatVisual("a", 150, 93, 14, 14),
                new SeatVisual("b", 250, 93, 14, 14),
            ],
            400,
            300,
            Overlays:
            [
                new BoardOverlay(90, 90, 20, 20, "讲台", IsRound: true),
            ]);

        var mask = DoorPlacementMask.FromPolarSeats(snapshot, center)!;

        mask.ClipBounds.Should().Be(new Rect(90, 90, 174, 20), "讲台也属于布局内容，裁剪框不能从讲台中间切过");
        mask.Contains(center).Should().BeTrue("讲台位于圆盘与内容包围盒内");
    }

    [Fact]
    public void 空布局_不生成蒙版()
    {
        DoorPlacementMask.FromGridSeats(SeatLayoutSnapshot.Empty).Should().BeNull();
        DoorPlacementMask.FromPolarSeats(SeatLayoutSnapshot.Empty, new Point(0, 0)).Should().BeNull();
    }
}
