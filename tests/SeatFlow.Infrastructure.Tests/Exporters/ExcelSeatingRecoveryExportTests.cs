using Microsoft.Extensions.Logging;
using NSubstitute;
using OfficeOpenXml;
using SeatFlow.Infrastructure.Serialization;
using SeatFlow.Infrastructure.Utils;

namespace SeatFlow.Infrastructure.Tests.Exporters;

/// <summary>
/// 导出侧的恢复载荷：隐藏表 + magic + 分块、Metadata 表合并、重名零宽标记、第二行批注。
/// </summary>
public class ExcelSeatingRecoveryExportTests
{
    private static SeatingRecoveryPayload CreatePayload() => new()
    {
        Venue = new RecoveryVenue
        {
            Id = "v1",
            Name = "教室",
            ContentHash = "venue-hash",
            File = new VenueFile
            {
                VenueId = "v1",
                Layout = new ClassroomLayoutDefinition
                {
                    Id = "v1",
                    Name = "教室",
                    Seats = [new GridSeat { Id = "s1", Row = 1, Column = 1 }],
                    Metadata = new GridLayoutMetadata { Rows = 1, Columns = 1, HasPodium = false }
                }
            }
        },
        Roster = new RecoveryRoster
        {
            Id = "d1",
            Name = "一班",
            StudentsHash = "roster-hash",
            File = new RosterFile
            {
                Description = "一班",
                Students =
                [
                    new Student { Id = "stu-1", Name = "张三" },
                    new Student { Id = "stu-2", Name = "张三" },
                    new Student { Id = "stu-3", Name = "李四" }
                ]
            }
        },
        Marks = ["stu-1", "stu-2"],
        ExpectedAssignments = new() { ["s1"] = "stu-1" }
    };

    private static LayoutSeatingExportModel CreateModel() => new()
    {
        LayoutName = "教室",
        LayoutType = LayoutType.Grid,
        Rows =
        [
            new ExportRow
            {
                Cells =
                [
                    new ExportCell { IsSeat = true, SeatId = "s1", StudentId = "stu-1", Text = "张三" },
                    new ExportCell { IsSeat = true, SeatId = "s2", StudentId = "stu-2", Text = "张三" },
                    new ExportCell { IsSeat = true, SeatId = "s3", StudentId = "stu-3", Text = "李四" }
                ]
            }
        ]
    };

    private static async Task<string> ExportAsync(SeatingRecoveryPayload? payload)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        var exporter = new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>());
        await exporter.ExportLayoutAsync(CreateModel(), path,
            new ExportOptions { IncludeMetadata = true, Recovery = payload });
        return path;
    }

    private static async Task<(string Path, string Sha)> ExportWithShaAsync(SeatingRecoveryPayload payload)
    {
        var sha = SeatingRecoveryPayloadCodec.ComputePayloadSha256(SeatingRecoveryPayloadCodec.Serialize(payload));
        return (await ExportAsync(payload), sha);
    }

    [Fact]
    public async Task ExportLayout_WritesHiddenSeatflowSheetAndNoMetadataSheet()
    {
        var (path, expectedSha) = await ExportWithShaAsync(CreatePayload());
        try
        {
            using var p = new ExcelPackage(new FileInfo(path));
            p.Workbook.Worksheets.Should().NotContain(w => w.Name == "Metadata");

            var sheet = p.Workbook.Worksheets.Single(w => w.Name == SeatingRecoveryConstants.SheetName);
            sheet.Hidden.Should().Be(eWorkSheetHidden.Hidden);
            sheet.Cells[1, 1].Text.Should().Be(SeatingRecoveryConstants.Magic);
            sheet.Cells[2, 1].Text.Should().Be(expectedSha);
            sheet.Cells[3, 1].Text.Length.Should().BeLessThanOrEqualTo(SeatingRecoveryConstants.ChunkSize);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ExportLayout_MarksOnlyDuplicateNamesInCells()
    {
        var path = await ExportAsync(CreatePayload());
        try
        {
            using var p = new ExcelPackage(new FileInfo(path));
            var ws = p.Workbook.Worksheets["Seating"];

            var first = ws.Cells[4, 1].Text;
            var second = ws.Cells[4, 2].Text;
            var third = ws.Cells[4, 3].Text;

            first.Should().NotBe("张三");
            ZeroWidthMarkCodec.Strip(first).Should().Be("张三");
            ZeroWidthMarkCodec.TryReadIndex(first, out var i0).Should().BeTrue();
            i0.Should().Be(0);
            ZeroWidthMarkCodec.TryReadIndex(second, out var i1).Should().BeTrue();
            i1.Should().Be(1);
            third.Should().Be("李四");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ExportLayout_AddsHintCommentOnSecondRow()
    {
        var path = await ExportAsync(CreatePayload());
        try
        {
            using var p = new ExcelPackage(new FileInfo(path));
            var comment = p.Workbook.Worksheets["Seating"].Cells[2, 1].Comment;
            comment.Should().NotBeNull();
            comment!.Text.Should().Contain("剪切");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ExportLayout_WithoutRecovery_KeepsMetadataSheet()
    {
        var path = await ExportAsync(null);
        try
        {
            using var p = new ExcelPackage(new FileInfo(path));
            p.Workbook.Worksheets.Should().Contain(w => w.Name == "Metadata");
            p.Workbook.Worksheets.Should().NotContain(w => w.Name == SeatingRecoveryConstants.SheetName);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ExportLayout_LargeRoster_ChunksIntoMultipleCells()
    {
        var payload = CreatePayload();
        payload.Roster.File.Students = Enumerable.Range(1, 2000)
            .Select(i => new Student { Id = $"stu-{Guid.NewGuid():N}", Name = Guid.NewGuid().ToString("N") })
            .ToList();

        var path = await ExportAsync(payload);
        try
        {
            using var p = new ExcelPackage(new FileInfo(path));
            var sheet = p.Workbook.Worksheets.Single(w => w.Name == SeatingRecoveryConstants.SheetName);
            var chunks = Enumerable.Range(3, 200)
                .Select(r => sheet.Cells[r, 1].Text)
                .TakeWhile(t => !string.IsNullOrEmpty(t))
                .ToList();

            chunks.Count.Should().BeGreaterThan(1);
            chunks.Should().OnlyContain(c => c.Length <= SeatingRecoveryConstants.ChunkSize);
        }
        finally { File.Delete(path); }
    }
}
