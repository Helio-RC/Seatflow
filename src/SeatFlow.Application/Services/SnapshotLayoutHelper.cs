using System.Text.Json;
using SeatFlow.Core.Models;
using SeatFlow.Infrastructure.Serialization;

namespace SeatFlow.Application.Services;

/// <summary>快照内嵌会场布局的读取状态。</summary>
internal enum EmbeddedLayoutReadStatus
{
    /// <summary>成功读取到嵌入布局。</summary>
    Success,
    /// <summary>快照未嵌入会场布局。</summary>
    Missing,
    /// <summary>嵌入布局 JSON 无有效解析。</summary>
    Invalid,
    /// <summary>反序列化结果为空。</summary>
    Empty
}

/// <summary>快照内嵌会场布局读取结果；日志由调用方按状态决定。</summary>
internal sealed record EmbeddedLayoutReadResult(
    EmbeddedLayoutReadStatus Status,
    ClassroomLayoutDefinition? Layout,
    Exception? Exception = null);

/// <summary>
/// 快照会场布局解析与快照种类判断辅助类，供 ApplicationFacade、三个历史加载器与回滚流程共用。
/// </summary>
internal static class SnapshotLayoutHelper
{
    /// <summary>快照 Metadata 中记录快照种类的键。</summary>
    internal const string SnapshotKindMetadataKey = "snapshotKind";

    /// <summary>回滚前自动备份快照的 metadata["snapshotKind"] 取值。</summary>
    internal const string RollbackBackupSnapshotKind = "rollbackBackup";

    /// <summary>回滚后恢复态快照的 metadata["snapshotKind"] 取值。</summary>
    internal const string RollbackResultSnapshotKind = "rollbackResult";

    private static readonly JsonSerializerOptions VenueFileReadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    static SnapshotLayoutHelper()
    {
        VenueFileReadOptions.Converters.Add(new SeatJsonConverter());
    }

    /// <summary>
    /// 从快照元数据中嵌入的会场 JSON 反序列化会场布局定义。
    /// 同时兼容 VenueFile 包装格式和 ClassroomLayoutDefinition 直接序列化的旧格式。
    /// </summary>
    internal static ClassroomLayoutDefinition? DeserializeVenueFromEmbeddedJson(string json)
    {
        // venueFile 格式（VenueFile 包装）
        var venueFile = JsonSerializer.Deserialize<VenueFile>(json, VenueFileReadOptions);
        if (venueFile?.Layout != null)
            return venueFile.Layout;
        // venueLayout 旧格式（ClassroomLayoutDefinition 直接序列化，兼容旧快照）
        return JsonSerializer.Deserialize<ClassroomLayoutDefinition>(json, VenueFileReadOptions);
    }

    /// <summary>
    /// 统一读取快照内嵌会场布局：兼容 venueFile / venueLayout 两个键，
    /// 并把“缺失 / 反序列化异常 / 空结果”归一化给调用方。
    /// </summary>
    internal static EmbeddedLayoutReadResult ReadEmbeddedLayout(SeatingSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var layoutJson = GetMetaStringFromMetadata(snapshot.Metadata, "venueFile")
            ?? GetMetaStringFromMetadata(snapshot.Metadata, "venueLayout");
        if (string.IsNullOrWhiteSpace(layoutJson))
            return new EmbeddedLayoutReadResult(EmbeddedLayoutReadStatus.Missing, null);

        try
        {
            var layout = DeserializeVenueFromEmbeddedJson(layoutJson);
            return layout is null
                ? new EmbeddedLayoutReadResult(EmbeddedLayoutReadStatus.Empty, null)
                : new EmbeddedLayoutReadResult(EmbeddedLayoutReadStatus.Success, layout);
        }
        catch (Exception ex)
        {
            return new EmbeddedLayoutReadResult(EmbeddedLayoutReadStatus.Invalid, null, ex);
        }
    }

    /// <summary>是否为回滚前自动备份快照（整排移动不得把它当作上一份排座结果）。</summary>
    internal static bool IsRollbackBackup(SeatingSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return string.Equals(
            GetMetaStringFromMetadata(snapshot.Metadata, SnapshotKindMetadataKey),
            RollbackBackupSnapshotKind,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// 从快照元数据字典中安全提取字符串值。
    /// 兼容 <see cref="string"/> 和 <see cref="System.Text.Json.JsonElement"/> 两种值类型。
    /// </summary>
    internal static string? GetMetaStringFromMetadata(Dictionary<string, object> meta, string key)
    {
        if (!meta.TryGetValue(key, out var value) || value is null) return null;
        return value switch
        {
            string s => s,
            System.Text.Json.JsonElement je => je.ValueKind == System.Text.Json.JsonValueKind.String
                ? je.GetString()
                : je.GetRawText(),
            _ => null
        };
    }
}
