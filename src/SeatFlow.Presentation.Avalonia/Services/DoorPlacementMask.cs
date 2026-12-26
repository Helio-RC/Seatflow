using System;
using Avalonia;
using SeatFlow.Presentation.Avalonia.Controls;

namespace SeatFlow.Presentation.Avalonia.Services;

/// <summary>门模式禁止放置区域（座位区）在预览板面上的形状。</summary>
public enum DoorPlacementMaskShape
{
    /// <summary>座位区外接矩形（Grid）。</summary>
    Rectangle,

    /// <summary>覆盖全部座位的圆盘（Polar）。</summary>
    Circle,
}

/// <summary>
/// 门模式下坐标位于座位区（含内部过道）的禁止放置区域蒙版，使用预览板面坐标（已归一化）。
/// Grid 为全部座位的包围矩形；Polar 为以极坐标原点为圆心、覆盖全部座位的圆盘。
/// Polar 圆盘另按布局内容（座位/讲台，不含门）的包围矩形裁剪（<see cref="ClipBounds"/>），
/// 避免只占部分角度时圆盘越出内容区/板面；Grid 无需额外裁剪。
/// 门只允许放在蒙版之外（会场四周）；已有门（包括蒙版内的门）仍可点击删除。
/// </summary>
public sealed record DoorPlacementMask(DoorPlacementMaskShape Shape, Rect Bounds, Rect? ClipBounds = null)
{
    /// <summary>判断板面坐标是否落在禁止放置区域内。</summary>
    public bool Contains(Point boardPoint)
    {
        if (ClipBounds is { } clip && !clip.Contains(boardPoint))
            return false;

        return Shape == DoorPlacementMaskShape.Circle
            ? IsInsideCircle(boardPoint)
            : Bounds.Contains(boardPoint);
    }

    /// <summary>构建 Grid 座位区蒙版；无座位时返回 null。</summary>
    public static DoorPlacementMask? FromGridSeats(SeatLayoutSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Seats.Count == 0)
            return null;

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var seat in snapshot.Seats)
        {
            minX = Math.Min(minX, seat.X);
            minY = Math.Min(minY, seat.Y);
            maxX = Math.Max(maxX, seat.X + seat.Width);
            maxY = Math.Max(maxY, seat.Y + seat.Height);
        }

        if (maxX <= minX || maxY <= minY)
            return null;

        return new DoorPlacementMask(
            DoorPlacementMaskShape.Rectangle,
            new Rect(minX, minY, maxX - minX, maxY - minY));
    }

    /// <summary>构建 Polar 座位区蒙版（以 <paramref name="boardOrigin"/> 为圆心的圆盘）；无座位时返回 null。</summary>
    public static DoorPlacementMask? FromPolarSeats(SeatLayoutSnapshot snapshot, Point boardOrigin)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Seats.Count == 0)
            return null;

        var radius = 0.0;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var seat in snapshot.Seats)
        {
            minX = Math.Min(minX, seat.X);
            minY = Math.Min(minY, seat.Y);
            maxX = Math.Max(maxX, seat.X + seat.Width);
            maxY = Math.Max(maxY, seat.Y + seat.Height);
            radius = Math.Max(radius, MaxCornerDistance(
                boardOrigin, seat.X, seat.Y, seat.X + seat.Width, seat.Y + seat.Height));
        }

        // 讲台等非门覆盖物也属于布局内容；裁剪框包含它们，避免蒙版从讲台中间切断。
        if (snapshot.Overlays is { Count: > 0 })
        {
            foreach (var overlay in snapshot.Overlays)
            {
                if (overlay.IsDoor) continue;
                minX = Math.Min(minX, overlay.X);
                minY = Math.Min(minY, overlay.Y);
                maxX = Math.Max(maxX, overlay.X + overlay.Width);
                maxY = Math.Max(maxY, overlay.Y + overlay.Height);
            }
        }

        if (radius <= 0 || maxX <= minX || maxY <= minY)
            return null;

        return new DoorPlacementMask(
            DoorPlacementMaskShape.Circle,
            new Rect(boardOrigin.X - radius, boardOrigin.Y - radius, radius * 2, radius * 2),
            new Rect(minX, minY, maxX - minX, maxY - minY));
    }

    private bool IsInsideCircle(Point point)
    {
        var radiusX = Bounds.Width / 2;
        var radiusY = Bounds.Height / 2;
        if (radiusX <= 0 || radiusY <= 0)
            return false;

        var dx = (point.X - (Bounds.X + radiusX)) / radiusX;
        var dy = (point.Y - (Bounds.Y + radiusY)) / radiusY;
        return (dx * dx) + (dy * dy) <= 1;
    }

    private static double MaxCornerDistance(Point center, double left, double top, double right, double bottom)
    {
        var dx = Math.Max(Math.Abs(left - center.X), Math.Abs(right - center.X));
        var dy = Math.Max(Math.Abs(top - center.Y), Math.Abs(bottom - center.Y));
        return Math.Sqrt((dx * dx) + (dy * dy));
    }
}
