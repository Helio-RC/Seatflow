using SeatFlow.Core.Models;
using SeatFlow.Core.Providers;
using SeatFlow.Core.Strategies;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SeatFlow.Application.Services;

/// <summary>
/// 整排移动的基准快照。包含用于识别新旧座位的完整座位集合与分配记录。
/// </summary>
internal sealed record RowShiftBaseSnapshot(
    string SnapshotId,
    HashSet<string> SeatIds,
    IReadOnlyDictionary<string, string> Assignments);

/// <summary>
/// 从同会场、同名单的最近已保存快照中加载整排移动基准。
/// 快照必须内嵌完整的会场布局；否则视为没有可用基准。
/// </summary>
internal class RowShiftHistoryLoader(
    ISeatingSnapshotRepository snapshotRepository,
    ILogger<RowShiftHistoryLoader>? logger = null)
{
    private readonly ISeatingSnapshotRepository _snapshotRepository = snapshotRepository
        ?? throw new ArgumentNullException(nameof(snapshotRepository));
    private readonly ILogger<RowShiftHistoryLoader> _logger = logger
        ?? NullLogger<RowShiftHistoryLoader>.Instance;

    /// <summary>
    /// 取同 <paramref name="venueId"/> + <paramref name="datasetId"/> 的最近快照。
    /// 最近一条匹配快照缺少嵌入会场布局时，不继续向前回溯，直接返回 null。
    /// </summary>
    public async Task<RowShiftBaseSnapshot?> LoadLatestAsync(
        string venueId,
        string datasetId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(venueId) || string.IsNullOrEmpty(datasetId))
        {
            _logger.LogDebug("整排移动：缺少会场或名单 ID，跳过基准快照加载");
            return null;
        }

        var snapshots = await _snapshotRepository.ListByVenueAsync(venueId, ct);
        var latest = snapshots
            .Where(s => string.Equals(s.LayoutId, venueId, StringComparison.Ordinal)
                && string.Equals(s.DatasetId, datasetId, StringComparison.Ordinal)
                && !SnapshotLayoutHelper.IsRollbackBackup(s))
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefault();
        if (latest is null)
        {
            _logger.LogDebug("整排移动：会场 {VenueId} / 名单 {DatasetId} 无已保存快照", venueId, datasetId);
            return null;
        }

        var readResult = SnapshotLayoutHelper.ReadEmbeddedLayout(latest);
        if (readResult.Status == EmbeddedLayoutReadStatus.Missing)
        {
            _logger.LogWarning(
                "整排移动：最近快照 {SnapshotId} 未嵌入会场布局，视为没有可用基准",
                latest.Id);
            return null;
        }
        if (readResult.Status == EmbeddedLayoutReadStatus.Invalid)
        {
            _logger.LogWarning(
                readResult.Exception,
                "整排移动：最近快照 {SnapshotId} 的嵌入会场布局无法解析，视为没有可用基准",
                latest.Id);
            return null;
        }
        if (readResult.Status == EmbeddedLayoutReadStatus.Empty || readResult.Layout is null)
        {
            _logger.LogWarning(
                "整排移动：最近快照 {SnapshotId} 的嵌入会场布局为空，视为没有可用基准",
                latest.Id);
            return null;
        }

        var layout = readResult.Layout;
        if (layout.Seats.Count == 0 || !RowShiftSupport.IsSupportedLayout(layout.Metadata, layout.Seats))
        {
            _logger.LogWarning(
                "整排移动：最近快照 {SnapshotId} 的嵌入会场不是可用的 Grid 座位布局，视为没有可用基准",
                latest.Id);
            return null;
        }

        return new RowShiftBaseSnapshot(
            latest.Id,
            layout.Seats.Select(s => s.Id).ToHashSet(StringComparer.Ordinal),
            new Dictionary<string, string>(latest.SeatAssignments, StringComparer.Ordinal));
    }
}
