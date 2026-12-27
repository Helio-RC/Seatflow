using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Avalonia.Views;

/// <summary>
/// 「会场与布局」页视图（M2：合并自由点管理 + 自绘预览）。
/// 说明：当前 <c>NavigationService</c> 尚未调用 <c>IPageLifecycle</c>，
/// 因此在 Loaded/Unloaded 桥接页面生命周期（进入时加载、离开时取消在途任务）。
/// </summary>
public partial class VenueConfigurationView : UserControl
{
    private CancellationTokenSource? _lifecycleCts;
    private VenueConfigurationViewModel? _observedViewModel;

    public VenueConfigurationView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _lifecycleCts?.Cancel();
        _lifecycleCts?.Dispose();
        _lifecycleCts = new CancellationTokenSource();

        ObserveViewModel(DataContext as VenueConfigurationViewModel);
        ApplyEditorViewport();

        if (DataContext is VenueConfigurationViewModel vm)
            _ = vm.OnEnterAsync(_lifecycleCts.Token);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        ObserveViewModel(null);

        _lifecycleCts?.Cancel();
        _lifecycleCts?.Dispose();
        _lifecycleCts = null;

        if (DataContext is VenueConfigurationViewModel vm)
            _ = vm.OnLeaveAsync();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        ObserveViewModel(DataContext as VenueConfigurationViewModel);
        ApplyEditorViewport();
    }

    /// <summary>订阅当前 VM 的「进入拾取模式」事件；切换 DataContext / 卸载时退订，避免重复触发。</summary>
    private void ObserveViewModel(VenueConfigurationViewModel? vm)
    {
        if (ReferenceEquals(_observedViewModel, vm)) return;

        if (_observedViewModel is not null)
            _observedViewModel.PreviewPickEntered -= OnPreviewPickEntered;

        _observedViewModel = vm;

        if (vm is not null)
            vm.PreviewPickEntered += OnPreviewPickEntered;
    }

    /// <summary>窄屏进入禁用座位/门放置模式时，把内联预览的标题区滚入视口；宽屏不滚。</summary>
    private void OnPreviewPickEntered(object? sender, EventArgs e)
    {
        if (DataContext is not VenueConfigurationViewModel vm || vm.PreviewLayout.IsPreviewSideBySide) return;

        // 等命令引起的绑定/布局完成后再按当前状态滚动（若期间已切回宽屏或退出模式则忽略）。
        Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is not VenueConfigurationViewModel current) return;
            if (current.PreviewLayout.IsPreviewSideBySide || !InlinePreviewCard.IsVisible) return;
            if (!current.IsPickingDisabledSeats && !current.IsPlacingDoors) return;

            ScrollInlinePreviewIntoView();
        });
    }

    /// <summary>
    /// 把内联预览（标题 + 画布）滚入视口：完整可见时不跳，否则让卡片顶部对齐视口顶部，
    /// 避免只露出标题、画布仍在屏外。
    /// </summary>
    private void ScrollInlinePreviewIntoView()
    {
        var viewportHeight = EditorScroll.Viewport.Height;
        if (viewportHeight <= 0) return;

        var topLeft = InlinePreviewCard.TranslatePoint(new Point(0, 0), EditorScroll);
        if (topLeft is null) return;

        var top = topLeft.Value.Y;
        var bottom = top + InlinePreviewCard.Bounds.Height;
        if (top >= 0 && bottom <= viewportHeight)
            return;

        var maxOffset = Math.Max(0, EditorScroll.Extent.Height - viewportHeight);
        var target = Math.Clamp(EditorScroll.Offset.Y + top, 0, maxOffset);
        EditorScroll.Offset = new Vector(EditorScroll.Offset.X, target);
    }

    /// <summary>窄屏列表抽屉遮罩点击：关闭列表抽屉。</summary>
    private void OnDrawerMaskPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is VenueConfigurationViewModel vm)
            vm.ListPanel.CloseCommand.Execute(null);
    }

    /// <summary>编辑区尺寸变化：把实际可用宽高交给 VM，用于宽屏两栏/窄屏单栏切换。</summary>
    private void OnEditorRegionSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is VenueConfigurationViewModel vm)
            vm.PreviewLayout.Update(e.NewSize.Width, e.NewSize.Height);
    }

    private void ApplyEditorViewport()
    {
        if (DataContext is VenueConfigurationViewModel vm && EditorRegion is not null)
            vm.PreviewLayout.Update(EditorRegion.Bounds.Width, EditorRegion.Bounds.Height);
    }

    /// <summary>门名称输入框失焦：空/纯空白回退默认名并去除首尾空白。</summary>
    private void OnDoorLabelLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DoorItem door }
            && DataContext is VenueConfigurationViewModel vm)
        {
            vm.NormalizeDoorLabel(door);
        }
    }

    /// <summary>门名称输入框回车：立即规范化并消费按键（无需等待失焦）。</summary>
    private void OnDoorLabelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (sender is Control { DataContext: DoorItem door }
            && DataContext is VenueConfigurationViewModel vm)
        {
            vm.NormalizeDoorLabel(door);
            e.Handled = true;
        }
    }
}
