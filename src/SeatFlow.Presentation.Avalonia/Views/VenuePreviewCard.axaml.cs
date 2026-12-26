using Avalonia;
using Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Avalonia.Views;

/// <summary>会场页预览卡片（宽屏右列 / 窄屏内联共用）。</summary>
public partial class VenuePreviewCard : UserControl
{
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
