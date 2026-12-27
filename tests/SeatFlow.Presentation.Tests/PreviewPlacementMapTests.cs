using Avalonia;
using FluentAssertions;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Services;

namespace SeatFlow.Presentation.Tests;

/// <summary>预览板面坐标↔存储坐标映射与归一化偏移测试。</summary>
public class PreviewPlacementMapTests
{
    private static GridLayoutMetadata CreateMetadata() => new()
    {
        Rows = 2,
        Columns = 4,
        SeatsPerDesk = 2,
        HorizontalSpacing = 40,
        VerticalSpacing = 10,
        OriginX = 200,
        OriginY = 200,
        IntraDeskSpacing = 12,
        InterDeskSpacing = 32,
        AisleWidth = 60,
        EmptyPositions = [new GridPosition { Row = 1, Column = 2 }],
    };

    [Fact]
    public void Grid映射_叠加视觉系数与归一化偏移_门坐标可往返()
    {
        var meta = CreateMetadata();
        var geometry = GridVisualGeometryBuilder.Build(meta);
        geometry.FactorX.Should().NotBe(1, "测试需要非 1 的 X 视觉系数");
        geometry.FactorY.Should().NotBe(1, "测试需要非 1 的 Y 视觉系数");

        var door = new BoardOverlay(10, 20, 36, 24, "门", IsDoor: true);
        var snapshot = VenueGridPreviewBuilder.Build(meta, null, [door], out var map);
        var doorOverlay = snapshot.Overlays!.Single(o => o.IsDoor);

        map.ScaleX.Should().Be(geometry.FactorX);
        map.ScaleY.Should().Be(geometry.FactorY);
        var expectedBoard = new Point(
            (10 * geometry.FactorX) + map.OffsetX,
            (20 * geometry.FactorY) + map.OffsetY);
        doorOverlay.X.Should().BeApproximately(expectedBoard.X, 0.001);
        doorOverlay.Y.Should().BeApproximately(expectedBoard.Y, 0.001);

        map.TryToStored(new Point(doorOverlay.X, doorOverlay.Y), out var stored).Should().BeTrue();
        stored.X.Should().BeApproximately(10, 1e-6);
        stored.Y.Should().BeApproximately(20, 1e-6);
        map.ToBoard(stored).X.Should().BeApproximately(doorOverlay.X, 1e-6);
        map.ToBoard(stored).Y.Should().BeApproximately(doorOverlay.Y, 1e-6);

        for (var i = 0; i < 1000; i++)
        {
            var expected = new Point((i * 0.37) - 40, (i * 0.23) + 5);
            map.TryToStored(map.ToBoard(expected), out var roundTrip).Should().BeTrue();
            roundTrip.X.Should().BeApproximately(expected.X, 1e-6);
            roundTrip.Y.Should().BeApproximately(expected.Y, 1e-6);
        }
    }

    [Fact]
    public void 两个不同Grid布局_各自偏移与门overlay一致()
    {
        var first = CreateMetadata();
        var second = CreateMetadata();
        second.Rows = 3;
        second.Columns = 3;
        second.OriginX = 80;
        second.OriginY = 60;
        second.VerticalSpacing = 18;
        second.EmptyPositions = [];

        foreach (var meta in new[] { first, second })
        {
            var door = new BoardOverlay(10, 20, 36, 24, "门", IsDoor: true);
            var snapshot = VenueGridPreviewBuilder.Build(meta, null, [door], out var map);
            var doorOverlay = snapshot.Overlays!.Single(o => o.IsDoor);

            map.OffsetX.Should().NotBe(0);
            map.OffsetY.Should().NotBe(0);
            map.ToBoard(new Point(10, 20)).X.Should().BeApproximately(doorOverlay.X, 0.001);
            map.ToBoard(new Point(10, 20)).Y.Should().BeApproximately(doorOverlay.Y, 0.001);
            map.TryToStored(new Point(doorOverlay.X, doorOverlay.Y), out var stored).Should().BeTrue();
            stored.X.Should().BeApproximately(10, 1e-6);
            stored.Y.Should().BeApproximately(20, 1e-6);
        }
    }

    [Fact]
    public void Grid映射_门宽高不随视觉系数放大()
    {
        var meta = CreateMetadata();
        var door = new BoardOverlay(10, 20, 36, 24, "门", IsDoor: true);

        var snapshot = VenueGridPreviewBuilder.Build(meta, null, [door], out _);

        var doorOverlay = snapshot.Overlays!.Single(o => o.IsDoor);
        doorOverlay.Width.Should().Be(36);
        doorOverlay.Height.Should().Be(24);
    }

    [Fact]
    public void 归一化_返回的偏移量能把原始坐标平移到快照坐标()
    {
        SeatVisual[] seats =
        [
            new("a", 100, 50, 20, 20),
            new("b", -20, 140, 20, 20),
        ];

        var snapshot = SeatLayoutSnapshotNormalizer.Normalize(seats, [], out var offsetX, out var offsetY);

        offsetX.Should().BeApproximately(SeatLayoutSnapshotNormalizer.ContentPadding - (-20), 0.001);
        offsetY.Should().BeApproximately(SeatLayoutSnapshotNormalizer.ContentPadding - 50, 0.001);
        snapshot.Seats.Single(s => s.Id == "a").X
            .Should().BeApproximately(100 + offsetX, 0.001);
        snapshot.Seats.Single(s => s.Id == "b").Y
            .Should().BeApproximately(140 + offsetY, 0.001);

        // Polar/Freeform 的 Scale=1：用归一化偏移构造映射后，原始点→板面点应与快照一致。
        var map = new PreviewPlacementMap(offsetX, offsetY, 1, 1);
        var board = map.ToBoard(new Point(-20, 140));
        board.X.Should().BeApproximately(snapshot.Seats.Single(s => s.Id == "b").X, 0.001);
        board.Y.Should().BeApproximately(snapshot.Seats.Single(s => s.Id == "b").Y, 0.001);
    }

    [Fact]
    public void 归一化_空内容返回空快照且偏移为零()
    {
        var snapshot = SeatLayoutSnapshotNormalizer.Normalize([], [], out var offsetX, out var offsetY);

        snapshot.Should().BeSameAs(SeatLayoutSnapshot.Empty);
        offsetX.Should().Be(0);
        offsetY.Should().Be(0);
    }

    [Fact]
    public void 非正比例_映射标记无效且不能反算()
    {
        var map = new PreviewPlacementMap(0, 0, 0, 1);

        map.IsValid.Should().BeFalse();
        map.TryToStored(new Point(1, 1), out _).Should().BeFalse();
    }
}
