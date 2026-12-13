namespace SeatFlow.Presentation.Avalonia.ViewModels;

/// <summary>
/// 设置页「数据统计」一行的加载状态：未取到（正在统计）/ 已加载 / 加载失败。
/// 失败必须与「加载中」区分开，否则读不到统计时界面会一直停在「正在统计…」。
/// </summary>
public enum DataStatisticsState
{
    /// <summary>尚未取到（初始或正在统计）。</summary>
    Loading,

    /// <summary>已取到真实条数。</summary>
    Loaded,

    /// <summary>读取失败。</summary>
    Failed,
}
