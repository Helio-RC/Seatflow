using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SeatFlow.Core.Models;
using SeatFlow.Infrastructure.Serialization;

namespace SeatFlow.Infrastructure.Utils;

/// <summary>
/// 文件内容哈希工具。
/// 会场/名单的序列化口径集中在这里，保证「导出端算出的哈希」与「落盘后文件里的哈希」可比。
/// </summary>
public static class ContentHashHelper
{
    /// <summary>会场文件序列化口径（与 <c>JsonVenueRepository</c> 读写一致）。</summary>
    public static JsonSerializerOptions VenueSerializerOptions { get; } = CreateVenueOptions();

    /// <summary>名单读写口径（与 <c>JsonStudentDatasetRepository</c> 一致）。</summary>
    public static JsonSerializerOptions RosterSerializerOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static JsonSerializerOptions CreateVenueOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new SeatJsonConverter());
        return options;
    }

    /// <summary>计算 JSON 字符串的 SHA256 哈希（十六进制）。</summary>
    public static string ComputeSha256(string json)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>
    /// 计算会场文件的内容哈希（口径与 <c>JsonVenueRepository.SaveAsync</c> 的首次序列化一致）。
    /// 调用前 <see cref="VenueFile.ContentHash"/> 应为空，否则会把它一起算进去。
    /// </summary>
    public static string ComputeVenueContentHash(VenueFile venueFile)
        => ComputeSha256(JsonSerializer.Serialize(venueFile, VenueSerializerOptions));

    /// <summary>
    /// 计算名单的学生哈希：按 <see cref="Student.Id"/> 排序后序列化，顺序无关
    /// （与 <c>RosterFile.StudentsHash</c> 的口径一致）。
    /// </summary>
    public static string ComputeRosterStudentsHash(IReadOnlyList<Student> students)
    {
        var ordered = students.OrderBy(s => s.Id).ToList();
        return ComputeSha256(JsonSerializer.Serialize(ordered, RosterSerializerOptions));
    }
}
