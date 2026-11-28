using System.Text.Json;
using SeatFlow.Infrastructure.Migration;
using SeatFlow.Infrastructure.Utils;

namespace SeatFlow.Infrastructure.Tests.Services;

/// <summary>
/// 会场/名单哈希共用算法：导出端与落盘端必须用同一份序列化口径，
/// 否则"哈希一致 → 跳过写入"的判定会永远失败。
/// </summary>
public class ContentHashHelperTests
{
    private static ClassroomLayoutDefinition CreateLayout() => new()
    {
        Id = "v1",
        Name = "教室",
        Seats = [new GridSeat { Id = "s1", Row = 1, Column = 1 }],
        Metadata = new GridLayoutMetadata { Rows = 1, Columns = 1, HasPodium = false }
    };

    [Fact]
    public void ComputeVenueContentHash_MatchesSerializerRoundTrip()
    {
        var file = new VenueFile
        {
            Version = FileVersionInfo.GetCurrentVersion("venue"),
            VenueId = "v1",
            Layout = CreateLayout()
        };
        var expected = ContentHashHelper.ComputeSha256(
            JsonSerializer.Serialize(file, ContentHashHelper.VenueSerializerOptions));

        ContentHashHelper.ComputeVenueContentHash(file).Should().Be(expected);
    }

    [Fact]
    public void ComputeVenueContentHash_IsStableAcrossCalls()
    {
        var file = new VenueFile
        {
            Version = FileVersionInfo.GetCurrentVersion("venue"),
            VenueId = "v1",
            Layout = CreateLayout()
        };

        ContentHashHelper.ComputeVenueContentHash(file)
            .Should().Be(ContentHashHelper.ComputeVenueContentHash(file));
    }

    [Fact]
    public void ComputeVenueContentHash_StableAfterSerializeDeserializeRoundTrip()
    {
        // 语义级保真的核心契约：写出文件后读回再算哈希，必须与写出时一致
        var file = new VenueFile
        {
            Version = FileVersionInfo.GetCurrentVersion("venue"),
            VenueId = "v1",
            Layout = CreateLayout()
        };
        file.ContentHash = ContentHashHelper.ComputeVenueContentHash(file);

        var json = JsonSerializer.Serialize(file, ContentHashHelper.VenueSerializerOptions);
        var reloaded = JsonSerializer.Deserialize<VenueFile>(json, ContentHashHelper.VenueSerializerOptions)!;
        reloaded.ContentHash = null;

        ContentHashHelper.ComputeVenueContentHash(reloaded).Should().Be(file.ContentHash);
    }

    [Fact]
    public void ComputeRosterStudentsHash_IsOrderIndependent()
    {
        var a = new Student { Id = "b", Name = "乙" };
        var b = new Student { Id = "a", Name = "甲" };

        ContentHashHelper.ComputeRosterStudentsHash([a, b])
            .Should().Be(ContentHashHelper.ComputeRosterStudentsHash([b, a]));
    }

    [Fact]
    public void ComputeRosterStudentsHash_ChangesWhenStudentChanges()
    {
        var one = new Student { Id = "a", Name = "甲" };
        var other = new Student { Id = "a", Name = "甲改" };

        ContentHashHelper.ComputeRosterStudentsHash([one])
            .Should().NotBe(ContentHashHelper.ComputeRosterStudentsHash([other]));
    }
}
