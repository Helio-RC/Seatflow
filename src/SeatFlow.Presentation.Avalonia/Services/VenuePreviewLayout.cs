using System;

namespace SeatFlow.Presentation.Avalonia.Services;

/// <summary>
/// 会场页预览的响应式布局计算：按编辑区实际宽高决定宽屏两栏/窄屏单栏、
/// 预览列宽与画布高度。阈值与上下限集中在这里，视图只负责提供实测尺寸。
/// </summary>
public static class VenuePreviewLayout
{
    /// <summary>
    /// 编辑区宽度达到该值（含）时预览与配置并排；复用外壳紧凑档断点，
    /// 由编辑区实际容器宽度决定（ADR-015 补充的页面级例外）。
    /// </summary>
    public const double SideBySideMinWidth = LayoutBreakpoints.Compact;

    public const double PreviewColumnMinWidth = 380;
    public const double PreviewColumnMaxWidth = 520;
    public const double PreviewColumnWidthRatio = 0.4;

    public const double PreviewMinCanvasHeight = 380;

    /// <summary>
    /// 预览卡片在宽屏下的固定 chrome 预留：右列外边距 24 + 卡片内边距 32 +
    /// 两行头部（标题/操作行约 26 + 提示行约 17–34 + 行距/下边距约 12）。
    /// 提示换行时按两行预留，避免右列常态出现滚动条。
    /// </summary>
    public const double PreviewChromeHeight = 132;

    /// <summary>编辑区宽度是否达到并排阈值。</summary>
    public static bool IsSideBySide(double editorWidth)
        => editorWidth >= SideBySideMinWidth;

    /// <summary>宽屏右列宽度：编辑区宽度的 40%，限制在 380–520px。</summary>
    public static double ColumnWidth(double editorWidth)
        => Math.Clamp(editorWidth * PreviewColumnWidthRatio, PreviewColumnMinWidth, PreviewColumnMaxWidth);

    /// <summary>预览画布高度：宽屏占满编辑区视口（最小 380px），窄屏固定 380px。</summary>
    public static double CanvasHeight(double editorHeight, bool sideBySide)
        => sideBySide
            ? Math.Max(PreviewMinCanvasHeight, editorHeight - PreviewChromeHeight)
            : PreviewMinCanvasHeight;
}
