using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Avalonia.Views;

/// <summary>会场页预览卡片（宽屏右列 / 窄屏内联共用）。</summary>
public partial class VenuePreviewCard : UserControl
{
    private VenueConfigurationViewModel? _observedViewModel;
    private bool _isLoaded;

    public static readonly StyledProperty<double> CanvasHeightProperty =
        AvaloniaProperty.Register<VenuePreviewCard, double>(
            nameof(CanvasHeight), VenuePreviewLayout.PreviewMinCanvasHeight);

    /// <summary>画布区域高度（窄屏固定 380，宽屏按编辑区视口计算）。</summary>
    public double CanvasHeight
    {
        get => GetValue(CanvasHeightProperty);
        set => SetValue(CanvasHeightProperty, value);
    }

    public VenuePreviewCard()
    {
        InitializeComponent();
        PreviewCanvas.PropertyChanged += OnCanvasPropertyChanged;
        PreviewCanvas.SizeChanged += OnCanvasSizeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        ObserveViewModel(DataContext as VenueConfigurationViewModel);
        UpdateDoorMask();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        ObserveViewModel(null);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (!_isLoaded) return;

        ObserveViewModel(DataContext as VenueConfigurationViewModel);
        UpdateDoorMask();
    }

    /// <summary>订阅当前 VM 的蒙版/预览变化；切换 DataContext 或卸载时退订，避免旧 VM 继续驱动蒙版。</summary>
    private void ObserveViewModel(VenueConfigurationViewModel? vm)
    {
        if (ReferenceEquals(_observedViewModel, vm)) return;

        if (_observedViewModel is not null)
            _observedViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _observedViewModel = vm;

        if (vm is not null)
            vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VenueConfigurationViewModel.IsDoorMaskVisible)
            or nameof(VenueConfigurationViewModel.PreviewDoorMask)
            or nameof(VenueConfigurationViewModel.PreviewSnapshot))
            UpdateDoorMask();
    }

    private void OnCanvasPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == SeatingCanvas.ZoomProperty
            || e.Property == SeatingCanvas.PanOffsetProperty
            || e.Property == SeatingCanvas.SnapshotProperty)
            UpdateDoorMask();
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateDoorMask();

    /// <summary>把 VM 的座位区蒙版（板面坐标）换算成画布坐标，驱动模糊蒙版覆盖到当前座位区。</summary>
    private void UpdateDoorMask()
    {
        if (!_isLoaded) return;

        var mask = (DataContext as VenueConfigurationViewModel)?.PreviewDoorMask;
        if (mask is null) return;

        var rect = PreviewCanvas.BoardRectToCanvas(mask.Bounds);
        if (rect.Width <= 0 || rect.Height <= 0) return;

        Canvas.SetLeft(DoorMask, rect.X);
        Canvas.SetTop(DoorMask, rect.Y);
        DoorMask.Width = rect.Width;
        DoorMask.Height = rect.Height;
        DoorMask.CornerRadius = mask.Shape == DoorPlacementMaskShape.Circle
            ? new CornerRadius(Math.Min(rect.Width, rect.Height) / 2)
            : default;
        // Polar 的圆盘按内容包围矩形（座位/讲台）裁剪，避免部分角度布局（如半圆）时蒙版越出板面。
        DoorMaskLayer.Clip = mask.ClipBounds is { } clip
            ? new RectangleGeometry(PreviewCanvas.BoardRectToCanvas(clip))
            : null;
    }

    private void OnPreviewSeatClicked(object? sender, SeatEventArgs e)
    {
        if (DataContext is VenueConfigurationViewModel vm && e.Seat is { } seat)
            vm.OnPreviewSeatClicked(seat);
    }

    private void OnPreviewBoardClicked(object? sender, BoardClickEventArgs e)
    {
        if (DataContext is VenueConfigurationViewModel vm)
            vm.OnPreviewBoardClicked(e.BoardPosition);
    }
}
