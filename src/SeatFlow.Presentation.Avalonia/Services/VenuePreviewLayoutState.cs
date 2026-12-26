using CommunityToolkit.Mvvm.ComponentModel;

namespace SeatFlow.Presentation.Avalonia.Services;

/// <summary>
/// 会场页编辑区视口的响应式布局状态（宽屏两栏 / 窄屏单栏、右列宽、画布高）。
/// 由视图在编辑区尺寸变化时喂入实测宽高；不参与会场脏检查。
/// </summary>
public sealed class VenuePreviewLayoutState : ObservableObject
{
    /// <summary>编辑区够宽时预览与配置并排。</summary>
    public bool IsPreviewSideBySide { get; private set; }

    /// <summary>宽屏右列宽度（窄屏隐藏，不使用）。</summary>
    public double PreviewColumnWidth { get; private set; } = VenuePreviewLayout.PreviewColumnMinWidth;

    /// <summary>预览画布高度（宽屏按视口计算，窄屏 380）。</summary>
    public double PreviewCanvasHeight { get; private set; } = VenuePreviewLayout.PreviewMinCanvasHeight;

    /// <summary>非正尺寸忽略；仅变化时通知。</summary>
    public void Update(double width, double height)
    {
        if (width <= 0 || height <= 0) return;

        var sideBySide = VenuePreviewLayout.IsSideBySide(width);
        var columnWidth = VenuePreviewLayout.ColumnWidth(width);
        var canvasHeight = VenuePreviewLayout.CanvasHeight(height, sideBySide);

        if (IsPreviewSideBySide != sideBySide)
        {
            IsPreviewSideBySide = sideBySide;
            OnPropertyChanged(nameof(IsPreviewSideBySide));
        }

        if (!PreviewColumnWidth.Equals(columnWidth))
        {
            PreviewColumnWidth = columnWidth;
            OnPropertyChanged(nameof(PreviewColumnWidth));
        }

        if (!PreviewCanvasHeight.Equals(canvasHeight))
        {
            PreviewCanvasHeight = canvasHeight;
            OnPropertyChanged(nameof(PreviewCanvasHeight));
        }
    }
}
