using Microsoft.Extensions.Logging;
using NSubstitute;
using OfficeOpenXml;
using SeatFlow.Infrastructure.Readers;

namespace SeatFlow.Infrastructure.Tests.Readers;

/// <summary>
/// xlsx 恢复载荷解析：往返、拒绝分类、视角还原与重名标记读取。
/// </summary>
public class XlsxSeatingResultReaderTests
{
    private static readonly XlsxSeatingResultReader Reader = new();

    public XlsxSeatingResultReaderTests()
    {
        // 直接构造 ExcelPackage 时需要许可证（导出器构造时会设，这里补上以生成"非 SeatFlow"样本）
        ExcelPackage.License.SetNonCommercialPersonal("SeatFlow");
    }

    private static ClassroomLayoutDefinition CreateLayout() => new()
    {
        Id = "v1",
        Name = "教室",
        LayoutType = LayoutType.Grid,
        Metadata = new GridLayoutMetadata { Rows = 2, Columns = 2, HasPodium = false },
        Seats =
        [
            new GridSeat { Id = "s1", Row = 1, Column = 1 },
            new GridSeat { Id = "s2", Row = 1, Column = 2 },
            new GridSeat { Id = "s3", Row = 2, Column = 1 },
            new GridSeat { Id = "s4", Row = 2, Column = 2 }
        ]
    };

    private static SeatingRecoveryPayload CreatePayload(bool duplicateNames = false) => new()
    {
        Venue = new RecoveryVenue { Id = "v1", Name = "教室", ContentHash = "h", File = new VenueFile { VenueId = "v1", Layout = CreateLayout() } },
        Roster = new RecoveryRoster
        {
            Id = "d1",
            Name = "一班",
            StudentsHash = "s",
            File = new RosterFile
            {
                Description = "一班",
                Students = duplicateNames
                    ? [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "张三" }]
                    : [new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-3", Name = "李四" }]
            }
        },
        Marks = duplicateNames ? ["stu-1", "stu-2"] : [],
        ExpectedAssignments = new() { ["s1"] = "stu-1" },
        Grid = new RecoveryGrid
        {
            LayoutType = nameof(LayoutType.Grid),
            RowCount = 2,
            ColCount = 2,
            Cells =
            [
                new RecoveryGridCell { R = 1, C = 1, Kind = RecoveryGridCellKinds.Seat, SeatId = "s1" },
                new RecoveryGridCell { R = 1, C = 2, Kind = RecoveryGridCellKinds.Seat, SeatId = "s2" },
                new RecoveryGridCell { R = 2, C = 1, Kind = RecoveryGridCellKinds.Seat, SeatId = "s3" },
                new RecoveryGridCell { R = 2, C = 2, Kind = RecoveryGridCellKinds.Seat, SeatId = "s4" }
            ]
        }
    };

    /// <summary>导出一份带载荷的 xlsx（默认学生视角、4 个座位、1 人已分配）。</summary>
    private static byte[] CreateExport(SeatingRecoveryPayload? payload = null,
        LayoutPerspective perspective = LayoutPerspective.StudentView)
    {
        payload ??= CreatePayload();
        payload.Perspective = perspective.ToString();
        var layout = CreateLayout();
        var model = LayoutSeatingExportModel.FromLayout(layout,
            new Dictionary<string, string> { ["s1"] = "stu-1" },
            new Dictionary<string, string> { ["stu-1"] = "张三", ["stu-2"] = "张三", ["stu-3"] = "李四" });
        model.ApplyPerspective(perspective);

        var exporter = new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>());
        return exporter.ExportLayoutBytesAsync(model, new ExportOptions { IncludeMetadata = true, Recovery = payload })
            .GetAwaiter().GetResult();
    }

    [Fact]
    public void Read_RoundTripsExport()
    {
        var parse = Reader.Read(CreateExport());

        parse.Status.Should().Be(SeatingResultStatus.Ok);
        parse.Payload!.Venue.Id.Should().Be("v1");
        parse.Payload.ExpectedAssignments.Should().ContainKey("s1");
        parse.CellTexts.Should().HaveCount(4);
        parse.CellTexts.Should().ContainSingle(c => c.SeatId == "s1" && c.Text == "张三");
        parse.CellTexts.Should().OnlyContain(c => c.MarkIndex == null);
        parse.PayloadSha256.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Read_TeacherViewExport_MapsBackToStudentViewSeats()
    {
        var studentView = Reader.Read(CreateExport(perspective: LayoutPerspective.StudentView));
        var teacherView = Reader.Read(CreateExport(perspective: LayoutPerspective.TeacherView));

        teacherView.Status.Should().Be(SeatingResultStatus.Ok);
        teacherView.CellTexts
            .OrderBy(c => c.Row).ThenBy(c => c.Column)
            .Should().BeEquivalentTo(studentView.CellTexts.OrderBy(c => c.Row).ThenBy(c => c.Column));
    }

    [Fact]
    public void Read_PlainXlsx_ReturnsNotSeatFlow()
    {
        using var package = new ExcelPackage();
        package.Workbook.Worksheets.Add("Students").Cells[1, 1].Value = "姓名";
        var bytes = package.GetAsByteArray();

        Reader.Read(bytes).Status.Should().Be(SeatingResultStatus.NotSeatFlow);
    }

    [Fact]
    public void Read_CsvRenamedToXlsx_ReturnsNotSeatFlow()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("SeatId,StudentId\nseat1,student1\n");

        Reader.Read(bytes).Status.Should().Be(SeatingResultStatus.NotSeatFlow);
    }

    [Fact]
    public void Read_MissingRecoverySheet_ReturnsNotSeatFlow()
    {
        // 模拟"文档检查器清掉隐藏内容"：删掉 seatflow 表
        var bytes = CreateExport();
        using (var package = new ExcelPackage(new MemoryStream(bytes)))
        {
            package.Workbook.Worksheets.Delete(SeatingRecoveryConstants.SheetName);
            bytes = package.GetAsByteArray();
        }

        Reader.Read(bytes).Status.Should().Be(SeatingResultStatus.NotSeatFlow);
    }

    [Fact]
    public void Read_TruncatedChunk_ReturnsCorrupted()
    {
        var bytes = CreateExport();
        using (var package = new ExcelPackage(new MemoryStream(bytes)))
        {
            var sheet = package.Workbook.Worksheets[SeatingRecoveryConstants.SheetName];
            sheet.Cells[3, 1].Value = "!!!not-base64!!!";
            bytes = package.GetAsByteArray();
        }

        Reader.Read(bytes).Status.Should().Be(SeatingResultStatus.Corrupted);
    }

    [Fact]
    public void Read_UnknownMajorVersion_ReturnsUnsupportedVersion()
    {
        var payload = CreatePayload();
        payload.PayloadVersion = "2.0";

        Reader.Read(CreateExport(payload)).Status.Should().Be(SeatingResultStatus.UnsupportedVersion);
    }

    [Fact]
    public void Read_RowCountMismatch_ReturnsStructureChanged()
    {
        var bytes = CreateExport();
        using (var package = new ExcelPackage(new MemoryStream(bytes)))
        {
            package.Workbook.Worksheets["Seating"].DeleteRow(4);
            bytes = package.GetAsByteArray();
        }

        Reader.Read(bytes).Status.Should().Be(SeatingResultStatus.StructureChanged);
    }

    [Fact]
    public void Read_DuplicateNameCell_ReportsMarkIndex()
    {
        var parse = Reader.Read(CreateExport(CreatePayload(duplicateNames: true)));

        parse.Status.Should().Be(SeatingResultStatus.Ok);
        var first = parse.CellTexts.Single(c => c.SeatId == "s1");
        first.Text.Should().Be("张三");
        first.MarkIndex.Should().Be(0);
    }

    [Fact]
    public async Task Read_FreeformPayload_ReturnsUnsupportedLayout()
    {
        var layout = new ClassroomLayoutDefinition { Id = "f1", Name = "自由", LayoutType = LayoutType.Freeform };
        layout.Seats.Add(new FreeformSeat { Id = "f-seat-1", X = 10, Y = 20 });

        var payload = CreatePayload();
        payload.Venue.File = new VenueFile { VenueId = "f1", Layout = layout };
        payload.Grid = new RecoveryGrid
        {
            LayoutType = nameof(LayoutType.Freeform),
            RowCount = 1,
            ColCount = 1,
            Cells = [new RecoveryGridCell { R = 1, C = 1, Kind = RecoveryGridCellKinds.Seat, SeatId = "f-seat-1" }]
        };

        var model = LayoutSeatingExportModel.FromLayout(layout,
            new Dictionary<string, string> { ["f-seat-1"] = "stu-1" },
            new Dictionary<string, string> { ["stu-1"] = "张三" });
        var bytes = await new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>())
            .ExportLayoutBytesAsync(model, new ExportOptions { IncludeMetadata = true, Recovery = payload },
                TestContext.Current.CancellationToken);

        Reader.Read(bytes).Status.Should().Be(SeatingResultStatus.UnsupportedLayout);
    }

    [Fact]
    public async Task Read_EmptyLayout_ReturnsOkWithNoCells()
    {
        // 0 座位（空会场）也要允许导入：还原"空会场 + 名单"
        var layout = new ClassroomLayoutDefinition
        {
            Id = "v1",
            Name = "空教室",
            LayoutType = LayoutType.Grid,
            Metadata = new GridLayoutMetadata { Rows = 0, Columns = 0, HasPodium = false }
        };

        var payload = CreatePayload();
        payload.Venue.File = new VenueFile { VenueId = "v1", Layout = layout };
        payload.Grid = new RecoveryGrid { LayoutType = nameof(LayoutType.Grid), RowCount = 0, ColCount = 0 };
        payload.ExpectedAssignments = [];

        var model = LayoutSeatingExportModel.FromLayout(layout, [], []);
        var bytes = await new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>())
            .ExportLayoutBytesAsync(model, new ExportOptions { IncludeMetadata = true, Recovery = payload },
                TestContext.Current.CancellationToken);

        var parse = Reader.Read(bytes);
        parse.Status.Should().Be(SeatingResultStatus.Ok);
        parse.CellTexts.Should().BeEmpty();
    }
}
