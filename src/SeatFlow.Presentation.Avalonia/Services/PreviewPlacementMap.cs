using Avalonia;

namespace SeatFlow.Presentation.Avalonia.Services;

/// <summary>
/// 会场预览板面坐标与会场元数据坐标之间的映射：
/// 板面坐标 = 存储坐标 × 视觉系数 + 归一化平移量。
/// Grid 的视觉系数来自 <see cref="GridVisualGeometryBuilder"/>，Polar/Freeform 为 1。
/// </summary>
public sealed record PreviewPlacementMap(
    double OffsetX,
    double OffsetY,
    double ScaleX,
    double ScaleY)
{
    /// <summary>映射是否可用于反算（视觉系数必须为正数）。</summary>
    public bool IsValid => ScaleX > 0 && ScaleY > 0;

    /// <summary>存储坐标 → 板面坐标。</summary>
    public Point ToBoard(Point stored)
        => new((stored.X * ScaleX) + OffsetX, (stored.Y * ScaleY) + OffsetY);

    /// <summary>板面坐标 → 存储坐标；比例非法时返回 false。</summary>
    public bool TryToStored(Point board, out Point stored)
    {
        if (!IsValid)
        {
            stored = default;
            return false;
        }

        stored = new Point((board.X - OffsetX) / ScaleX, (board.Y - OffsetY) / ScaleY);
        return true;
    }
}
