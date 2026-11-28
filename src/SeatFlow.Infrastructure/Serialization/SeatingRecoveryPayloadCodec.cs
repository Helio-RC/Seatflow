using System.Text.Json;
using SeatFlow.Core.Models;
using SeatFlow.Infrastructure.Utils;

namespace SeatFlow.Infrastructure.Serialization;

/// <summary>
/// 恢复载荷的序列化口径（紧凑 JSON + camelCase + 座位多态转换器）。
/// 导出（写隐藏表）与导入（读隐藏表）共用同一份 options，保证哈希可比。
/// </summary>
public static class SeatingRecoveryPayloadCodec
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new SeatJsonConverter());
        return options;
    }

    /// <summary>序列化载荷为紧凑 JSON。</summary>
    public static string Serialize(SeatingRecoveryPayload payload)
        => JsonSerializer.Serialize(payload, Options);

    /// <summary>反序列化载荷；失败返回 null（由调用方归类为 Corrupted）。</summary>
    public static SeatingRecoveryPayload? Deserialize(string json)
        => JsonSerializer.Deserialize<SeatingRecoveryPayload>(json, Options);

    /// <summary>计算载荷 JSON 的 SHA256（写入隐藏表第二行，导入时校验）。</summary>
    public static string ComputePayloadSha256(string payloadJson)
        => ContentHashHelper.ComputeSha256(payloadJson);
}
