namespace SeatFlow.Core.Models;

/// <summary>
/// 设置页「存储」板块的数据统计：各业务数据类别的条数（不含设置与策略配置）。
/// </summary>
/// <param name="RosterCount">学生数据集（名单）个数。</param>
/// <param name="VenueCount">会场个数。</param>
/// <param name="SnapshotCount">历史快照条数。</param>
public sealed record DataStatistics(int RosterCount, int VenueCount, int SnapshotCount);

/// <summary>
/// 设置页「删除数据」的作用范围（仅业务数据；应用设置与策略配置不在此列，因此不会被删除）。
/// </summary>
/// <param name="Rosters">是否删除全部学生数据集。</param>
/// <param name="Venues">是否删除全部会场。</param>
/// <param name="Snapshots">是否删除全部历史快照。</param>
public sealed record DataDeletionSelection(bool Rosters, bool Venues, bool Snapshots)
{
    /// <summary>是否至少选中一个类别。</summary>
    public bool HasSelection => Rosters || Venues || Snapshots;

    /// <summary>全部类别。</summary>
    public static DataDeletionSelection All { get; } = new(true, true, true);
}

/// <summary>
/// 数据删除结果：各类别实际删除的条数。
/// </summary>
/// <param name="Rosters">已删除的学生数据集个数。</param>
/// <param name="Venues">已删除的会场个数。</param>
/// <param name="Snapshots">已删除的历史快照条数。</param>
public sealed record DataDeletionResult(int Rosters, int Venues, int Snapshots)
{
    /// <summary>合计删除条数。</summary>
    public int Total => Rosters + Venues + Snapshots;
}
