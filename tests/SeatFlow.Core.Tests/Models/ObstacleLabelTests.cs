using System.Text.Json;

namespace SeatFlow.Core.Tests.Models;

public class ObstacleLabelTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [Fact]
    public void 名称_序列化为camelCase的label()
    {
        var obstacle = new Obstacle { Type = "Door", Label = "后门" };

        var json = JsonSerializer.Serialize(obstacle, Options);

        using var document = JsonDocument.Parse(json);
        document.RootElement.TryGetProperty("label", out var label).Should().BeTrue("键名应为 camelCase");
        label.GetString().Should().Be("后门");
    }

    [Fact]
    public void 无名称_JSON不包含label字段()
    {
        var obstacle = new Obstacle { Type = "Door", Label = null };

        var json = JsonSerializer.Serialize(obstacle, Options);

        json.Should().NotContain("\"label\"");
    }

    [Fact]
    public void 旧JSON无label字段_反序列化后Label为null()
    {
        const string json =
            """{"id":"o1","x":10,"y":20,"width":36,"height":24,"type":"Door"}""";

        var obstacle = JsonSerializer.Deserialize<Obstacle>(json, Options);

        obstacle.Should().NotBeNull();
        obstacle!.Id.Should().Be("o1");
        obstacle.X.Should().Be(10);
        obstacle.Y.Should().Be(20);
        obstacle.Width.Should().Be(36);
        obstacle.Height.Should().Be(24);
        obstacle.Type.Should().Be("Door");
        obstacle.Label.Should().BeNull();
    }

    [Fact]
    public void 带label的JSON_往返字段一致()
    {
        var original = new Obstacle
        {
            Id = "o2",
            X = 1.5,
            Y = 2.5,
            Width = 36,
            Height = 24,
            Type = "Door",
            Label = "侧门",
        };

        var json = JsonSerializer.Serialize(original, Options);
        var roundTrip = JsonSerializer.Deserialize<Obstacle>(json, Options);

        roundTrip.Should().NotBeNull();
        roundTrip!.Id.Should().Be("o2");
        roundTrip.X.Should().Be(1.5);
        roundTrip.Y.Should().Be(2.5);
        roundTrip.Width.Should().Be(36);
        roundTrip.Height.Should().Be(24);
        roundTrip.Type.Should().Be("Door");
        roundTrip.Label.Should().Be("侧门");
    }
}
