namespace SeatFlow.Core.Models;

/// <summary>
/// 设置页「存储」板块的数据统计：各业务数据类别的条数（不含设置与策略配置）。
/// </summary>
/// <param name="RosterCount">学生数据集（名单）个数。</param>
/// <param name="VenueCount">会场个数。</param>
/// <param name="SnapshotCount">历史快照条数。</param>
public sealed record DataStatistics(int RosterCount, int VenueCount, int SnapshotCount);

/// <summary>
/// 设置页「删除数据」的作用范围。
/// 三类业务数据（名单 / 会场 / 快照）默认参与；<see cref="AppSettings"/> 是显式的额外选项
/// （删除后应用配置回到默认，下次启动会重新走首次设置引导）。策略配置不在此列。
/// </summary>
/// <param name="Rosters">是否删除全部学生数据集。</param>
/// <param name="Venues">是否删除全部会场。</param>
/// <param name="Snapshots">是否删除全部历史快照。</param>
/// <param name="AppSettings">是否删除应用配置（AppSettings.json）。</param>
public sealed record DataDeletionSelection(
    bool Rosters, bool Venues, bool Snapshots, bool AppSettings = false)
{
    /// <summary>是否至少选中一个类别。</summary>
    public bool HasSelection => Rosters || Venues || Snapshots || AppSettings;

    /// <summary>全部类别（含应用配置）。</summary>
    public static DataDeletionSelection All { get; } = new(true, true, true, true);

    /// <summary>三类业务数据（不含应用配置），即对话框的默认勾选。</summary>
    public static DataDeletionSelection BusinessDataOnly { get; } = new(true, true, true);
}

/// <summary>
/// 数据删除结果：各类别实际删除的条数。
/// </summary>
/// <param name="Rosters">已删除的学生数据集个数。</param>
/// <param name="Venues">已删除的会场个数。</param>
/// <param name="Snapshots">已删除的历史快照条数。</param>
/// <param name="AppSettings">是否删除了应用配置。</param>
public sealed record DataDeletionResult(
    int Rosters, int Venues, int Snapshots, bool AppSettings = false)
{
    /// <summary>合计删除条数（应用配置计入 1 项）。</summary>
    public int Total => Rosters + Venues + Snapshots + (AppSettings ? 1 : 0);
}
