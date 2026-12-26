using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>会场页响应式预览视图：宽屏右侧并排 / 窄屏内联、窄屏滚动与状态保持。</summary>
public class VenuePreviewResponsiveViewTests
{
    private static async Task<VenueConfigurationViewModel> CreateLoadedVmAsync()
    {
        var h = await CreateLoadedAsync(GridLayout(rows: 4, columns: 4));
        return h.Vm;
    }

    [AvaloniaFact]
    public async Task 视图_宽屏右侧并排预览_窄屏切换为内联预览()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();

        var inline = view.FindControl<VenuePreviewCard>("InlinePreviewCard")!;
        var side = view.FindControl<VenuePreviewCard>("SidePreviewCard")!;
        var sideScroll = view.FindControl<ScrollViewer>("SidePreviewScroll")!;

        await WaitUntilAsync(() =>
            vm.PreviewLayout.IsPreviewSideBySide && side.IsVisible && !inline.IsVisible
            && sideScroll.Viewport.Height > 0);
        vm.PreviewLayout.PreviewColumnWidth.Should().BeInRange(380, 520);
        vm.PreviewLayout.PreviewCanvasHeight.Should().BeGreaterThanOrEqualTo(380);
        sideScroll.Extent.Height.Should().BeLessThanOrEqualTo(
            sideScroll.Viewport.Height + 0.5, "宽屏右列不应常态出现纵向滚动（chrome 预留须覆盖两行头部）");
        window.CaptureRenderedFrame().Should().NotBeNull();

        window.Width = 1000;
        window.UpdateLayout();
        await WaitUntilAsync(() =>
            !vm.PreviewLayout.IsPreviewSideBySide && inline.IsVisible && !side.IsVisible);
        vm.PreviewLayout.PreviewCanvasHeight.Should().Be(380, "窄屏画布保持固定高度");
    }

    [AvaloniaFact]
    public async Task 宽屏_右侧预览不随配置列滚动()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        await WaitUntilAsync(() => vm.PreviewLayout.IsPreviewSideBySide);

        var canvas = view.FindControl<VenuePreviewCard>("SidePreviewCard")!
            .FindControl<SeatingCanvas>("PreviewCanvas")!;
        var before = canvas.TranslatePoint(new Point(0, 0), window)!.Value;
        var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
        scroll.Offset = new Vector(0, 200);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        scroll.Offset.Y.Should().BeGreaterThan(0, "配置列确实发生了滚动");
        canvas.TranslatePoint(new Point(0, 0), window)!.Value.Should().Be(before);
    }

    [AvaloniaFact]
    public async Task 宽窄切换_保留门数据与门模式()
    {
        var h = await CreateLoadedAsync(GridLayout(rows: 4, columns: 4, doors: [Door("o1")]));
        var vm = h.Vm;
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        await WaitUntilAsync(() => vm.PreviewLayout.IsPreviewSideBySide);
        vm.ToggleDoorPlacingCommand.Execute(null);
        var labels = vm.DoorItems.Select(d => d.Label).ToList();

        window.Width = 1000;
        window.UpdateLayout();
        await WaitUntilAsync(() => !vm.PreviewLayout.IsPreviewSideBySide);

        vm.IsPlacingDoors.Should().BeTrue("宽窄切换不退出当前模式");
        vm.DoorItems.Select(d => d.Label).Should().Equal(labels);
    }

    [AvaloniaFact]
    public async Task 窄屏进入门模式_滚动到内联预览_退出不回滚()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1000, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        window.CaptureRenderedFrame();

        var inline = view.FindControl<VenuePreviewCard>("InlinePreviewCard")!;
        await WaitUntilAsync(() => !vm.PreviewLayout.IsPreviewSideBySide && inline.IsVisible);
        var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
        var before = scroll.Offset.Y;

        vm.ToggleDoorPlacingCommand.Execute(null);

        await WaitUntilAsync(() => scroll.Offset.Y > before + 1);
        AssertPreviewCanvasVisible(inline, scroll);
        var after = scroll.Offset.Y;
        vm.ToggleDoorPlacingCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(150);
        Dispatcher.UIThread.RunJobs();

        scroll.Offset.Y.Should().BeApproximately(after, 0.5, "退出模式不应滚回配置顶部");
    }

    [AvaloniaFact]
    public async Task 窄屏进入禁用座位模式_滚动到内联预览()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1000, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        window.CaptureRenderedFrame();

        var inline = view.FindControl<VenuePreviewCard>("InlinePreviewCard")!;
        await WaitUntilAsync(() => !vm.PreviewLayout.IsPreviewSideBySide && inline.IsVisible);
        var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
        var before = scroll.Offset.Y;

        vm.ToggleDisabledSeatsPickingCommand.Execute(null);

        await WaitUntilAsync(() => scroll.Offset.Y > before + 1);
        AssertPreviewCanvasVisible(inline, scroll);
        vm.IsPickingDisabledSeats.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task 宽屏进入门模式_不滚动配置列()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        window.CaptureRenderedFrame();

        await WaitUntilAsync(() => vm.PreviewLayout.IsPreviewSideBySide);
        var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
        var before = scroll.Offset.Y;

        vm.ToggleDoorPlacingCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(150);
        Dispatcher.UIThread.RunJobs();

        scroll.Offset.Y.Should().BeApproximately(before, 0.5, "宽屏预览已在右侧可见，不应滚动配置列");
    }

    [AvaloniaFact]
    public async Task 窄屏_预览已完整可见_进入模式不滚动()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1000, Height = 3000, Content = view };
        window.Show();
        window.UpdateLayout();
        window.CaptureRenderedFrame();

        var inline = view.FindControl<VenuePreviewCard>("InlinePreviewCard")!;
        await WaitUntilAsync(() => !vm.PreviewLayout.IsPreviewSideBySide && inline.IsVisible);
        var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
        var topLeft = inline.TranslatePoint(new Point(0, 0), scroll);
        topLeft.Should().NotBeNull();
        topLeft!.Value.Y.Should().BeGreaterThanOrEqualTo(0);
        (topLeft.Value.Y + inline.Bounds.Height).Should()
            .BeLessThanOrEqualTo(scroll.Viewport.Height + 0.5, "测试前提：整张预览卡片初始完全可见");
        var before = scroll.Offset.Y;

        vm.ToggleDoorPlacingCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(150);
        Dispatcher.UIThread.RunJobs();

        scroll.Offset.Y.Should().BeApproximately(before, 0.5, "预览已完整可见时不应跳转");
    }

    [AvaloniaFact]
    public async Task 切换DataContext_旧VM事件不再驱动当前视图()
    {
        var h1 = await CreateLoadedAsync(GridLayout(rows: 4, columns: 4));
        var h2 = await CreateLoadedAsync(GridLayout(rows: 4, columns: 4));
        var view = new VenueConfigurationView { DataContext = h1.Vm };
        var window = new Window { Width = 1000, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();

        view.DataContext = h2.Vm;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        await WaitUntilAsync(() => !h2.Vm.PreviewLayout.IsPreviewSideBySide);

        h2.Vm.ToggleDoorPlacingCommand.Execute(null);
        var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
        await WaitUntilAsync(() => scroll.Offset.Y > 0);
        scroll.Offset = new Vector(0, 0);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // 当前 DataContext 是 h2 且 h2 仍处于门模式；若旧 VM 未退订，h1 的进入事件会误触发滚动。
        h1.Vm.ToggleDoorPlacingCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(150);
        Dispatcher.UIThread.RunJobs();

        scroll.Offset.Y.Should().Be(0, "切换 DataContext 时必须退订旧 VM 的 PreviewPickEntered");
    }

    [AvaloniaFact]
    public async Task 视图_在右侧预览点击放置门_再点击同一门删除()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        await WaitUntilAsync(() => vm.PreviewLayout.IsPreviewSideBySide);

        vm.ToggleDoorPlacingCommand.Execute(null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var side = view.FindControl<VenuePreviewCard>("SidePreviewCard")!;
        var canvas = side.FindControl<SeatingCanvas>("PreviewCanvas")!;
        var snapshot = vm.PreviewSnapshot!;
        canvas.AutoFit = false;
        var fit = Math.Min(
            (canvas.Bounds.Width - (SeatingCanvas.BoardMargin * 2)) / snapshot.BoardWidth,
            (canvas.Bounds.Height - (SeatingCanvas.BoardMargin * 2)) / snapshot.BoardHeight);
        canvas.Zoom = Math.Clamp(fit, SeatingCanvas.MinZoom, SeatingCanvas.MaxZoom);
        canvas.PanOffset = default;

        var click = ToWindowPoint(canvas, window, new Point(snapshot.BoardWidth + 8, snapshot.BoardHeight / 2));
        window.MouseDown(click, MouseButton.Left);
        window.MouseUp(click, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        vm.DoorItems.Should().ContainSingle("视图预览的点击应经 BoardClicked 转给 VM 放置门");
        vm.PreviewSnapshot!.BoardWidth.Should().BeGreaterThan(snapshot.BoardWidth, "板面外的门应自动扩展画布");
        var door = vm.PreviewSnapshot!.Overlays!.Single(o => o.IsDoor);
        var deleteClick = ToWindowPoint(canvas, window, new Point(door.X + 18, door.Y + 12));

        window.MouseDown(deleteClick, MouseButton.Left);
        window.MouseUp(deleteClick, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        vm.DoorItems.Should().BeEmpty("再次点击已放置的门应删除");
    }

    [AvaloniaFact]
    public async Task 视图_门模式显示座位区模糊蒙版_点击蒙版内不放置门_退出后隐藏()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        await WaitUntilAsync(() => vm.PreviewLayout.IsPreviewSideBySide);

        vm.ToggleDoorPlacingCommand.Execute(null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var side = view.FindControl<VenuePreviewCard>("SidePreviewCard")!;
        var canvas = side.FindControl<SeatingCanvas>("PreviewCanvas")!;
        var maskVisual = side.FindControl<Border>("DoorMask")!;
        maskVisual.IsVisible.Should().BeTrue("门模式应显示座位区蒙版");
        maskVisual.IsHitTestVisible.Should().BeFalse("蒙版不能拦截画布点击");
        maskVisual.BackdropEffect.Should().BeOfType<BlurEffect>("蒙版应使用模糊效果");

        await WaitUntilAsync(() =>
        {
            var mask = vm.PreviewDoorMask;
            if (mask is null || !maskVisual.IsVisible || maskVisual.Bounds.Width <= 0)
                return false;

            var expected = canvas.BoardRectToCanvas(mask.Bounds);
            var topLeft = maskVisual.TranslatePoint(new Point(0, 0), canvas);
            return topLeft is not null
                && Math.Abs(topLeft.Value.X - expected.X) < 1.5
                && Math.Abs(topLeft.Value.Y - expected.Y) < 1.5
                && Math.Abs(maskVisual.Bounds.Width - expected.Width) < 1.5
                && Math.Abs(maskVisual.Bounds.Height - expected.Height) < 1.5;
        });

        // 固定缩放后点击蒙版中心：蒙版下方的画布仍可点击，但 VM 拒绝在座位区中间放门。
        canvas.AutoFit = false;
        var snapshot = vm.PreviewSnapshot!;
        var fit = Math.Min(
            (canvas.Bounds.Width - (SeatingCanvas.BoardMargin * 2)) / snapshot.BoardWidth,
            (canvas.Bounds.Height - (SeatingCanvas.BoardMargin * 2)) / snapshot.BoardHeight);
        canvas.Zoom = Math.Clamp(fit, SeatingCanvas.MinZoom, SeatingCanvas.MaxZoom);
        canvas.PanOffset = default;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var mask = vm.PreviewDoorMask!;
        var center = new Point(
            mask.Bounds.X + (mask.Bounds.Width / 2),
            mask.Bounds.Y + (mask.Bounds.Height / 2));
        var click = ToWindowPoint(canvas, window, center);
        window.MouseDown(click, MouseButton.Left);
        window.MouseUp(click, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        vm.DoorItems.Should().BeEmpty("点击座位区蒙版内不能放置门");

        vm.ToggleDoorPlacingCommand.Execute(null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        maskVisual.IsVisible.Should().BeFalse("退出门模式后应隐藏蒙版");
    }

    [AvaloniaFact]
    public async Task 视图_Polar半圆门模式_蒙版按内容裁剪不越出板面()
    {
        var vm = await CreateLoadedVmAsync();
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        await WaitUntilAsync(() => vm.PreviewLayout.IsPreviewSideBySide);

        vm.SelectedLayoutType = SeatFlow.Core.Models.LayoutType.Polar;
        vm.PolarStartAngle = 0;
        vm.PolarEndAngle = 180;
        // 半圆布局的圆盘顶部会超出座位区包围盒（即本次修复要裁剪的部分）。
        await WaitUntilAsync(() =>
            vm.PreviewSnapshot?.Seats.Any(s => s.Ring is not null) == true
            && vm.PreviewDoorMask is { Bounds.Y: < -1 });

        vm.ToggleDoorPlacingCommand.Execute(null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var side = view.FindControl<VenuePreviewCard>("SidePreviewCard")!;
        var canvas = side.FindControl<SeatingCanvas>("PreviewCanvas")!;
        var layer = side.FindControl<Canvas>("DoorMaskLayer")!;
        var mask = vm.PreviewDoorMask!;
        var clipBoard = mask.ClipBounds!.Value;
        mask.Bounds.Y.Should().BeLessThan(clipBoard.Y, "圆盘顶部超出内容区，原始圆盘大于板面");

        await WaitUntilAsync(() =>
        {
            if (layer.Clip is not RectangleGeometry geometry)
                return false;

            var expected = canvas.BoardRectToCanvas(clipBoard);
            return Math.Abs(geometry.Rect.X - expected.X) < 1.5
                && Math.Abs(geometry.Rect.Y - expected.Y) < 1.5
                && Math.Abs(geometry.Rect.Width - expected.Width) < 1.5
                && Math.Abs(geometry.Rect.Height - expected.Height) < 1.5;
        });

        var board = canvas.BoardRectToCanvas(
            new Rect(0, 0, vm.PreviewSnapshot!.BoardWidth, vm.PreviewSnapshot.BoardHeight));
        var clip = canvas.BoardRectToCanvas(clipBoard);
        clip.X.Should().BeGreaterThanOrEqualTo(board.X - 0.5);
        clip.Y.Should().BeGreaterThanOrEqualTo(board.Y - 0.5);
        clip.Right.Should().BeLessThanOrEqualTo(board.Right + 0.5);
        clip.Bottom.Should().BeLessThanOrEqualTo(board.Bottom + 0.5);
    }

    [AvaloniaFact]
    public async Task 门名称_回车立即规范化并回退默认名()
    {
        var h = await CreateLoadedAsync(GridLayout(rows: 4, columns: 4, doors: [Door("o1")]));
        var view = new VenueConfigurationView { DataContext = h.Vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();
        await WaitUntilAsync(() => view.GetVisualDescendants()
            .OfType<TextBox>()
            .Any(tb => tb.DataContext is DoorItem));

        var textBox = view.GetVisualDescendants()
            .OfType<TextBox>()
            .First(tb => tb.DataContext is DoorItem);
        textBox.Text = "   ";
        textBox.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        h.Vm.DoorItems[0].Label.Should().Be(DoorName(1), "回车应立即规范化，而不是等到失焦");
    }

    private static void AssertPreviewCanvasVisible(VenuePreviewCard inline, ScrollViewer scroll)
    {
        var canvas = inline.FindControl<SeatingCanvas>("PreviewCanvas")!;
        var topLeft = canvas.TranslatePoint(new Point(0, 0), scroll);
        topLeft.Should().NotBeNull();
        topLeft!.Value.Y.Should().BeGreaterThanOrEqualTo(-0.5, "进入模式后预览画布顶部应在视口内");
        (topLeft.Value.Y + canvas.Bounds.Height).Should()
            .BeLessThanOrEqualTo(scroll.Viewport.Height + 0.5, "进入模式后预览画布应完整可见");
    }
}
