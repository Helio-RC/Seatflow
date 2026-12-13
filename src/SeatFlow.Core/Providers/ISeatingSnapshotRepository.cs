using System.Threading;
using SeatFlow.Core.Models;

namespace SeatFlow.Core.Providers;

public interface ISeatingSnapshotRepository
{
    Task SaveAsync(SeatingSnapshot snapshot, CancellationToken ct = default);
    Task<SeatingSnapshot?> LoadAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<SeatingSnapshot>> ListByVenueAsync(string venueId, CancellationToken ct = default);
    Task<IReadOnlyList<SeatingSnapshot>> ListAllAsync();

    /// <summary>快照总数（只统计文件，不反序列化快照内容）。</summary>
    Task<int> CountAsync(CancellationToken ct = default);

    /// <summary>全部快照 ID（只列举文件，不反序列化快照内容）。</summary>
    Task<IReadOnlyList<string>> ListIdsAsync(CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
    Task SaveVenueInfoAsync(string venueId, VenueSnapshotInfo info, CancellationToken ct = default);
}
