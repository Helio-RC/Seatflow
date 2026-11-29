using System;
using Avalonia;

namespace SeatFlow.Presentation.Avalonia.Controls;

/// <summary>指针手势的纯几何判定（画布与排座视图共用，避免阈值判断各写一份）。</summary>
internal static class PointerGesture
{
    /// <summary>当前点相对按下点是否已超过阈值（任一方向）。</summary>
    public static bool ExceedsThreshold(Point current, Point origin, double threshold)
        => Math.Abs(current.X - origin.X) > threshold
           || Math.Abs(current.Y - origin.Y) > threshold;
}
