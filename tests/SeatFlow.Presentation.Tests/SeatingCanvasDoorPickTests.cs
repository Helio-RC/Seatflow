using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using FluentAssertions;
using SeatFlow.Presentation.Avalonia.Controls;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>画布门拾取模式：轻点回调板面坐标，不触发座位点击、拖拽或平移。</summary>
public class SeatingCanvasDoorPickTests
{
    private static SeatLayoutSnapshot CreateSnapshot() => new(
        [
            new SeatVisual("s1", 0, 0, 50, 30, SeatLabel: "R1C1"),
            new SeatVisual("s2", 100, 0, 50, 30, SeatLabel: "R1C2"),
        ],
        200,
        120);

    private static (SeatingCanvas Canvas, Window Window) CreateCanvasWindow(bool autoFit = true)
    {
        var canvas = new SeatingCanvas { Snapshot = CreateSnapshot(), AutoFit = autoFit };
        var window = new Window { Width = 400, Height = 300, Content = canvas };
        window.Show();
        window.UpdateLayout();
        canvas.Zoom = 1.0;
        canvas.PanOffset = default;
        return (canvas, window);
    }

    [AvaloniaFact]
    public void 门模式_点击空白_触发BoardClicked而不触发座位点击()
    {
        var (canvas, window) = CreateCanvasWindow();
        canvas.IsDoorPicking = true;

        BoardClickEventArgs? clicked = null;
        var seatClicks = 0;
        var drops = 0;
        canvas.BoardClicked += (_, e) => clicked = e;
        canvas.SeatClicked += (_, _) => seatClicks++;
        canvas.SeatDropped += (_, _) => drops++;

        var point = ToCanvasPoint(canvas, new Point(30, 20));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);

        clicked.Should().NotBeNull();
        clicked!.BoardPosition.X.Should().BeApproximately(30, 0.01);
        clicked.BoardPosition.Y.Should().BeApproximately(20, 0.01);
        seatClicks.Should().Be(0);
        drops.Should().Be(0);
    }

    [AvaloniaFact]
    public void 门模式_点击座位区域_仍回调板面点击而不触发禁用选择()
    {
        var (canvas, window) = CreateCanvasWindow();
        canvas.IsDoorPicking = true;

        BoardClickEventArgs? clicked = null;
        var seatClicks = 0;
        canvas.BoardClicked += (_, e) => clicked = e;
        canvas.SeatClicked += (_, _) => seatClicks++;

        var point = ToCanvasPoint(canvas, new Point(10, 10));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);

        clicked.Should().NotBeNull("门模式下的座位区域也属于可点击板面");
        clicked!.BoardPosition.X.Should().BeApproximately(10, 0.01);
        clicked.BoardPosition.Y.Should().BeApproximately(10, 0.01);
        seatClicks.Should().Be(0);
    }

    [AvaloniaFact]
    public void 门模式_拖动超阈值_不触发BoardClicked也不拖拽座位()
    {
        var (canvas, window) = CreateCanvasWindow();
        canvas.IsDoorPicking = true;

        var boardClicks = 0;
        var drops = 0;
        canvas.BoardClicked += (_, _) => boardClicks++;
        canvas.SeatDropped += (_, _) => drops++;

        var start = ToCanvasPoint(canvas, new Point(10, 10));
        var end = ToCanvasPoint(canvas, new Point(50, 10));
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);

        boardClicks.Should().Be(0, "门模式下拖动视为误触");
        drops.Should().Be(0);
    }

    [AvaloniaFact]
    public void 门模式_缩放平移后_仍能反算正确的板面坐标()
    {
        var (canvas, window) = CreateCanvasWindow(autoFit: false);
        canvas.IsDoorPicking = true;
        canvas.Zoom = 2.0;
        canvas.PanOffset = new Vector(15, -10);

        BoardClickEventArgs? clicked = null;
        canvas.BoardClicked += (_, e) => clicked = e;

        var target = new Point(20, 15);
        var point = ToCanvasPoint(canvas, target);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);

        clicked.Should().NotBeNull();
        clicked!.BoardPosition.X.Should().BeApproximately(target.X, 0.5);
        clicked.BoardPosition.Y.Should().BeApproximately(target.Y, 0.5);
    }

    [AvaloniaFact]
    public void 门模式_触摸轻点_触发BoardClicked()
    {
        var (canvas, window) = CreateCanvasWindow();
        canvas.IsDoorPicking = true;

        BoardClickEventArgs? clicked = null;
        canvas.BoardClicked += (_, e) => clicked = e;

        var point = ToCanvasPoint(canvas, new Point(40, 30));
        var touch = window.TouchBegin(point);
        window.TouchEnd(touch, point);

        clicked.Should().NotBeNull("触摸设备也应能点击放置门");
        clicked!.BoardPosition.X.Should().BeApproximately(40, 0.5);
        clicked.BoardPosition.Y.Should().BeApproximately(30, 0.5);
    }
}
