using System.Text.Json;
using SeatFlow.Core.Providers;
using SeatFlow.Infrastructure.Serialization;
using Microsoft.Extensions.Logging;

namespace SeatFlow.Application.Tests.Services;

public class RowShiftHistoryLoaderTests
{
    private static readonly JsonSerializerOptions VenueFileWriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    static RowShiftHistoryLoaderTests()
    {
        VenueFileWriteOptions.Converters.Add(new SeatJsonConverter());
    }

    private static RowShiftHistoryLoader CreateLoader(out ISeatingSnapshotRepository repo)
    {
        repo = Substitute.For<ISeatingSnapshotRepository>();
        return new RowShiftHistoryLoader(repo, Substitute.For<ILogger<RowShiftHistoryLoader>>());
    }

    private static ClassroomLayoutDefinition CreateGridLayout()
        => new()
        {
            Id = "v1",
            Name = "测试会场",
            LayoutType = LayoutType.Grid,
            Metadata = new GridLayoutMetadata { Rows = 2, Columns = 2 },
            Seats =
            [
                new GridSeat { Id = "R1C1", Row = 1, Column = 1 },
                new GridSeat { Id = "R1C2", Row = 1, Column = 2 },
                new GridSeat { Id = "R2C1", Row = 2, Column = 1 },
                new GridSeat { Id = "R2C2", Row = 2, Column = 2 }
            ]
        };

    private static SeatingSnapshot CreateSnapshot(
        string id,
        string datasetId,
        DateTime createdAt,
        ClassroomLayoutDefinition? layout,
        Dictionary<string, string>? assignments = null)
    {
        var metadata = new Dictionary<string, object>();
        if (layout is not null)
        {
            var venueFile = new VenueFile { Layout = layout, Version = "1.1" };
            metadata["venueFile"] = JsonSerializer.Serialize(venueFile, VenueFileWriteOptions);
        }

        return new SeatingSnapshot
        {
            Id = id,
            LayoutId = "v1",
            DatasetId = datasetId,
            CreatedAt = createdAt,
            SeatAssignments = assignments ?? [],
            Metadata = metadata
        };
    }

    [Fact]
    public async Task LoadLatest_SelectsLatestSnapshotOfSameVenueAndDataset()
    {
        var loader = CreateLoader(out var repo);
        var layout = CreateGridLayout();
        var older = CreateSnapshot(
            "older", "d1", new DateTime(2026, 1, 1), layout,
            new Dictionary<string, string> { ["R1C1"] = "s1" });
        var newer = CreateSnapshot(
            "newer", "d1", new DateTime(2026, 1, 2), layout,
            new Dictionary<string, string> { ["R2C2"] = "s2" });
        var otherDataset = CreateSnapshot(
            "other", "d2", new DateTime(2026, 2, 1), layout,
            new Dictionary<string, string> { ["R1C1"] = "s9" });
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[] { older, newer, otherDataset });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().NotBeNull();
        result!.SnapshotId.Should().Be("newer");
        result.Assignments.Should().ContainKey("R2C2").WhoseValue.Should().Be("s2");
        result.SeatIds.Should().BeEquivalentTo(["R1C1", "R1C2", "R2C1", "R2C2"],
            "基准座位集合应包含上一份布局中的空座位");
    }

    [Fact]
    public async Task LoadLatest_IgnoresOtherDataset()
    {
        var loader = CreateLoader(out var repo);
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                CreateSnapshot("other", "d2", new DateTime(2026, 1, 1), CreateGridLayout())
            });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task LoadLatest_LatestMatchingWithoutEmbeddedLayout_DoesNotFallBackToOlder()
    {
        var loader = CreateLoader(out var repo);
        var older = CreateSnapshot("older", "d1", new DateTime(2026, 1, 1), CreateGridLayout());
        var latest = CreateSnapshot("latest", "d1", new DateTime(2026, 1, 2), layout: null);
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[] { older, latest });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().BeNull("最近一条匹配快照缺少嵌入布局时应视为无可用基准");
    }

    [Fact]
    public async Task LoadLatest_IgnoresRollbackBackupSnapshot()
    {
        var loader = CreateLoader(out var repo);
        var layout = CreateGridLayout();
        var normal = CreateSnapshot(
            "normal", "d1", new DateTime(2026, 1, 1), layout,
            new Dictionary<string, string> { ["R1C1"] = "s1" });
        var backup = CreateSnapshot(
            "backup", "d1", new DateTime(2026, 1, 2), layout,
            new Dictionary<string, string> { ["R2C2"] = "s2" });
        backup.Metadata[SnapshotLayoutHelper.SnapshotKindMetadataKey] =
            SnapshotLayoutHelper.RollbackBackupSnapshotKind;
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[] { normal, backup });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().NotBeNull();
        result!.SnapshotId.Should().Be("normal", "回滚前自动备份不能成为整排移动的基准");
    }

    [Fact]
    public async Task LoadLatest_EmptyEmbeddedLayoutSeats_ReturnsNull()
    {
        var loader = CreateLoader(out var repo);
        var emptyLayout = new ClassroomLayoutDefinition
        {
            Id = "v1",
            Name = "空会场",
            LayoutType = LayoutType.Grid,
            Metadata = new GridLayoutMetadata { Rows = 0, Columns = 0 },
            Seats = []
        };
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                CreateSnapshot("empty", "d1", new DateTime(2026, 1, 1), emptyLayout)
            });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().BeNull("零座位的嵌入布局不能作为整排移动基准");
    }

    [Fact]
    public async Task LoadLatest_NonGridEmbeddedLayout_ReturnsNull()
    {
        var loader = CreateLoader(out var repo);
        var polarLayout = new ClassroomLayoutDefinition
        {
            Id = "v1",
            Name = "极坐标会场",
            LayoutType = LayoutType.Polar,
            Metadata = new PolarLayoutMetadata { FrontRowCount = 1 },
            Seats =
            [
                new PolarSeat { Id = "P1", Ring = 1, Radius = 1, AngleDegrees = 0 }
            ]
        };
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                CreateSnapshot("polar", "d1", new DateTime(2026, 1, 1), polarLayout)
            });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().BeNull("非 Grid 的嵌入布局不能作为整排移动基准");
    }

    [Fact]
    public async Task LoadLatest_MalformedEmbeddedLayout_ReturnsNull()
    {
        var loader = CreateLoader(out var repo);
        var snapshot = new SeatingSnapshot
        {
            Id = "bad",
            LayoutId = "v1",
            DatasetId = "d1",
            CreatedAt = new DateTime(2026, 1, 1),
            Metadata = new Dictionary<string, object>
            {
                ["venueFile"] = "not-json"
            }
        };
        repo.ListByVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(new[] { snapshot });

        var result = await loader.LoadLatestAsync("v1", "d1", CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task LoadLatest_MissingIds_ReturnsNullWithoutQueryingRepository()
    {
        var loader = CreateLoader(out var repo);

        var noVenue = await loader.LoadLatestAsync("", "d1", CancellationToken.None);
        var noDataset = await loader.LoadLatestAsync("v1", "", CancellationToken.None);

        noVenue.Should().BeNull();
        noDataset.Should().BeNull();
        await repo.DidNotReceive().ListByVenueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
