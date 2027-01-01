using System.Text;
using Microsoft.Extensions.Logging;
using OfficeOpenXml;
using SeatFlow.Core.Exporters;
using SeatFlow.Core.Interfaces;
using SeatFlow.Core.Providers;
using SeatFlow.Core.Services;
using SeatFlow.Infrastructure.Exporters;
using SeatFlow.Infrastructure.Migration;
using SeatFlow.Infrastructure.Providers;
using SeatFlow.Infrastructure.Readers;
using SeatFlow.Infrastructure.Serialization;

namespace SeatFlow.Application.Tests.Services;

/// <summary>
/// 导出侧的恢复载荷：一律取自内存（当前布局 + 工作区学生），不读仓储原文。
/// </summary>
public class SeatingResultExportTests
{
    private static (ApplicationFacade Facade, IVenueRepository VenueRepo, IStudentDatasetRepository DatasetRepo) CreateFacade()
    {
        var serviceProvider = Substitute.For<IServiceProvider>();
        var snapshotRepo = Substitute.For<ISeatingSnapshotRepository>();
        var exporter = new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>());
        var appSettingsRepo = Substitute.For<IAppSettingsRepository>();
        var venueRepo = Substitute.For<IVenueRepository>();
        var datasetRepo = Substitute.For<IStudentDatasetRepository>();
        var manifestProvider = Substitute.For<StrategyManifestProvider>();
        var strategyConfigRepo = Substitute.For<StrategyConfigFileRepository>("/tmp/dummy_config_dir",
            new FileMigrationService([]),
            Substitute.For<ILogger<StrategyConfigFileRepository>>());
        var datasetConfigRepo = Substitute.For<StrategyDatasetConfigRepository>("/tmp/dummy_config_dir",
            new FileMigrationService([]),
            Substitute.For<ILogger<StrategyDatasetConfigRepository>>());
        var seatSetsService = Substitute.For<ISeatSetsService>();

        var facade = new ApplicationFacade(
            serviceProvider,
            snapshotRepo,
            new ISeatingPlanExporter[] { exporter },
            appSettingsRepo,
            venueRepo,
            datasetRepo,
            manifestProvider,
            strategyConfigRepo,
            datasetConfigRepo,
            seatSetsService,
            Substitute.For<ILogger<ApplicationFacade>>());
        return (facade, venueRepo, datasetRepo);
    }

    private static ClassroomLayoutDefinition CreateLayout() => new()
    {
        Id = "v1",
        Name = "教室",
        LayoutType = LayoutType.Grid,
        Metadata = new GridLayoutMetadata { Rows = 1, Columns = 2, HasPodium = false },
        Seats =
        [
            new GridSeat { Id = "s1", Row = 1, Column = 1 },
            new GridSeat { Id = "s2", Row = 1, Column = 2 }
        ]
    };

    private static SeatingWorkspace CreateWorkspace(ClassroomLayoutDefinition layout)
    {
        var workspace = new SeatingWorkspace(
            [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "李四" }],
            layout.Seats);
        workspace.TryAssignSeat("s1", "stu-1", out _);
        return workspace;
    }

    private static ExportOptions CreateOptions() => new()
    {
        Format = ExportFormat.Excel,
        IncludeMetadata = true
    };

    [Fact]
    public async Task ExportSeatingPlan_WritesPayloadFromMemoryState()
    {
        var (facade, _, _) = CreateFacade();
        var layout = CreateLayout();
        var workspace = CreateWorkspace(layout);

        var bytes = await facade.ExportSeatingPlanBytesAsync(
            workspace, layout, CreateOptions(), TestContext.Current.CancellationToken);
        var parse = new XlsxSeatingResultReader().Read(bytes);

        parse.Status.Should().Be(SeatingResultStatus.Ok);
        var payload = parse.Payload!;
        payload.Venue.Id.Should().Be("v1");
        payload.Venue.File.Layout.Seats.Should().HaveCount(2);
        payload.Venue.ContentHash.Should().NotBeNullOrEmpty();
        payload.Roster.File.Students.Select(s => s.Id).Should().BeEquivalentTo(["stu-1", "stu-2"]);
        payload.Roster.StudentsHash.Should().NotBeNullOrEmpty();
        payload.ExpectedAssignments.Should().Contain("s1", "stu-1");
        payload.Grid.Cells.Count(c => c.Kind == RecoveryGridCellKinds.Seat).Should().Be(2);
        payload.Grid.RowCount.Should().Be(1);
        payload.Grid.ColCount.Should().Be(2);
    }

    [Fact]
    public async Task ExportSeatingPlan_DoesNotReadVenueRepository()
    {
        var (facade, venueRepo, _) = CreateFacade();
        var layout = CreateLayout();
        var workspace = CreateWorkspace(layout);

        var bytes = await facade.ExportSeatingPlanBytesAsync(
            workspace, layout, CreateOptions(), TestContext.Current.CancellationToken);

        new XlsxSeatingResultReader().Read(bytes).Payload.Should().NotBeNull();
        await venueRepo.DidNotReceive().GetRawVenueFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExportSeatingPlan_TeacherPerspective_RecordsPerspectiveInPayload()
    {
        var (facade, _, _) = CreateFacade();
        var layout = CreateLayout();
        var workspace = CreateWorkspace(layout);

        var options = CreateOptions();
        options.Perspective = LayoutPerspective.TeacherView;
        var bytes = await facade.ExportSeatingPlanBytesAsync(
            workspace, layout, options, TestContext.Current.CancellationToken);

        var parse = new XlsxSeatingResultReader().Read(bytes);
        parse.Status.Should().Be(SeatingResultStatus.Ok);
        parse.Payload!.Perspective.Should().Be(nameof(LayoutPerspective.TeacherView));
        parse.CellTexts.Should().ContainSingle(c => c.SeatId == "s1" && c.Text == "张三");
    }

    [Fact]
    public async Task ExportSeatingPlan_WithoutLayout_WritesNoPayload()
    {
        var (facade, _, _) = CreateFacade();
        var workspace = CreateWorkspace(CreateLayout());

        var bytes = await facade.ExportSeatingPlanBytesAsync(
            workspace, null, CreateOptions(), TestContext.Current.CancellationToken);

        var parse = new XlsxSeatingResultReader().Read(bytes);
        parse.Status.Should().Be(SeatingResultStatus.NotSeatFlow);
    }
}
