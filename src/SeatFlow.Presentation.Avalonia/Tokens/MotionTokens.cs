using System;

namespace SeatFlow.Presentation.Avalonia.Tokens;

/// <summary>
/// 方向 B 动效令牌（03-ui-redesign §5 动效政策）。
/// 以 C# 常量提供，供 XAML 经 {x:Static} 用于 Transitions 的 Duration（TimeSpan 无法在 XAML 中直接构造）。
/// </summary>
public static class MotionTokens
{
    /// <summary>悬停/按下反馈（80–120ms）。</summary>
    public static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(120);

    /// <summary>侧栏折叠 / 浮层出现 / 交接卡（150–180ms）。</summary>
    public static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(180);

    /// <summary>对话框淡入 + 缩放（120ms）。</summary>
    public static readonly TimeSpan Modal = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// 长按按钮按下后的渐进加深（400ms）。
    /// <para>
    /// 双用途：既是动画时长，也是 <see cref="Controls.HoldRepeatButton.HoldDelay"/> 的默认长按判定阈值
    /// （同源，保证「颜色到最深」与「长按成立」同一刻）。改动它会同时改变按钮手感与动画节奏，
    /// 需要一起评审；`GenerateButtonAffordanceTests` 用断言钉住了 400ms 这个数值。
    /// </para>
    /// </summary>
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(400);
}
