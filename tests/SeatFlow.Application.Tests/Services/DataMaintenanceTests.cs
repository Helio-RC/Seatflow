using Microsoft.Extensions.Logging;
using NSubstitute;
using SeatFlow.Core.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Providers;
using SeatFlow.Core.Services;
using SeatFlow.Infrastructure.Migration;
using SeatFlow.Infrastructure.Providers;

namespace SeatFlow.Application.Tests.Services;

/// <summary>
/// 设置页「存储」板块的数据统计与删除：
/// 统计只汇总名单 / 会场 / 快照三类；删除按用户勾选的类别执行，
/// 且顺序固定为「快照 → 名单 → 会场」（先删引用关系，避免留下孤儿数据）。
/// </summary>
public class DataMaintenanceTests
{
    private static (ApplicationFacade Facade,
        ISeatingSnapshotRepository Snapshots,
        IVenueRepository Venues,
        IStudentDatasetRepository Datasets,
        IAppSettingsRepository AppSettings) CreateFacade()
    {
        var serviceProvider = Substitute.For<IServiceProvider>();
        var snapshots = Substitute.For<ISeatingSnapshotRepository>();
        var appSettings = Substitute.For<IAppSettingsRepository>();
        var venues = Substitute.For<IVenueRepository>();
        var datasets = Substitute.For<IStudentDatasetRepository>();
        var manifestProvider = Substitute.For<StrategyManifestProvider>();
        var strategyConfig = Substitute.For<StrategyConfigFileRepository>(
            "/tmp/dummy_config_dir",
            new FileMigrationService([]),
            Substitute.For<Microsoft.Extensions.Logging.ILogger<StrategyConfigFileRepository>>());
        var datasetConfig = Substitute.For<StrategyDatasetConfigRepository>(
            "/tmp/dummy_config_dir",
            new FileMigrationService([]),
            Substitute.For<Microsoft.Extensions.Logging.ILogger<StrategyDatasetConfigRepository>>());
        var seatSets = Substitute.For<ISeatSetsService>();
        var logger = Substitute.For<ILogger<ApplicationFacade>>();

        var facade = new ApplicationFacade(
            serviceProvider,
            snapshots,
            [],
            appSettings,
            venues,
            datasets,
            manifestProvider,
            strategyConfig,
            datasetConfig,
            seatSets,
            logger);

        return (facade, snapshots, venues, datasets, appSettings);
    }

    private static StudentDatasetInfo Dataset(string id) => new() { Id = id, Name = id };

    private static VenueSummary Venue(string id) => new(id, id);

    [Fact]
    public async Task 统计_汇总名单与会场与快照条数()
    {
        var (facade, snapshots, venues, datasets, appSettings) = CreateFacade();
        datasets.ListAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([Dataset("d1"), Dataset("d2")]));
        venues.ListVenueSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VenueSummary>>([Venue("v1"), Venue("v2"), Venue("v3")]));
        snapshots.CountAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(1));

        var stats = await facade.GetDataStatisticsAsync(CancellationToken.None);

        stats.Should().Be(new DataStatistics(2, 3, 1));
    }

    [Fact]
    public async Task 删除_只处理勾选的类别并返回各自条数()
    {
        var (facade, snapshots, venues, datasets, appSettings) = CreateFacade();
        datasets.ListAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([Dataset("d1"), Dataset("d2")]));
        venues.ListVenueIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<string>>(["v1"]));
        snapshots.ListIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["s1", "s2"]));

        // 名单不删：会场 + 快照
        var result = await facade.DeleteDataAsync(
            new DataDeletionSelection(Rosters: false, Venues: true, Snapshots: true),
            CancellationToken.None);

        result.Should().Be(new DataDeletionResult(Rosters: 0, Venues: 1, Snapshots: 2));
        result.Total.Should().Be(3);

        await datasets.DidNotReceive().DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await venues.Received(1).DeleteAsync("v1", Arg.Any<CancellationToken>());
        await snapshots.Received(1).DeleteAsync("s1", Arg.Any<CancellationToken>());
        await snapshots.Received(1).DeleteAsync("s2", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task 删除_顺序固定为快照再名单再会场()
    {
        var (facade, snapshots, venues, datasets, appSettings) = CreateFacade();
        var order = new List<string>();

        datasets.ListAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([Dataset("d1")]));
        venues.ListVenueIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<string>>(["v1"]));
        snapshots.ListIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["s1"]));

        snapshots.When(s => s.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("snapshot"));
        datasets.When(s => s.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("dataset"));
        venues.When(s => s.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("venue"));

        await facade.DeleteDataAsync(DataDeletionSelection.All, CancellationToken.None);

        order.Should().Equal("snapshot", "dataset", "venue");
    }

    [Fact]
    public async Task 删除应用配置_仅在勾选时删除_且排在业务数据之后()
    {
        var (facade, snapshots, venues, datasets, appSettings) = CreateFacade();
        var order = new List<string>();
        snapshots.ListIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["s1"]));
        venues.ListVenueIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<string>>(["v1"]));
        datasets.ListAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([Dataset("d1")]));

        snapshots.When(s => s.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("snapshot"));
        datasets.When(s => s.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("dataset"));
        venues.When(s => s.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("venue"));
        appSettings.When(s => s.DeleteAsync(Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("appSettings"));

        var result = await facade.DeleteDataAsync(DataDeletionSelection.All, CancellationToken.None);

        result.AppSettings.Should().BeTrue();
        order.Should().Equal("snapshot", "dataset", "venue", "appSettings");
    }

    [Fact]
    public async Task 删除_未勾选应用配置时保留配置()
    {
        var (facade, snapshots, venues, datasets, appSettings) = CreateFacade();
        venues.ListVenueIdsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<string>>(["v1"]));

        var result = await facade.DeleteDataAsync(
            DataDeletionSelection.BusinessDataOnly, CancellationToken.None);

        result.AppSettings.Should().BeFalse();
        await appSettings.DidNotReceive().DeleteAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task 删除_未勾选任何类别时不做任何删除()
    {
        var (facade, snapshots, venues, datasets, appSettings) = CreateFacade();

        var result = await facade.DeleteDataAsync(
            new DataDeletionSelection(Rosters: false, Venues: false, Snapshots: false),
            CancellationToken.None);

        result.Total.Should().Be(0);
        await snapshots.DidNotReceive().ListIdsAsync(Arg.Any<CancellationToken>());
        await appSettings.DidNotReceive().DeleteAsync(Arg.Any<CancellationToken>());
        await venues.DidNotReceive().ListVenueIdsAsync(Arg.Any<CancellationToken>());
        await datasets.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
    }
}
