using System.IO.Compression;
using System.Text;
using OfficeOpenXml;
using SeatFlow.Core.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Infrastructure.Serialization;
using SeatFlow.Infrastructure.Utils;

namespace SeatFlow.Infrastructure.Readers;

/// <summary>
/// 读取工作台 xlsx 产物中的隐藏恢复表（<c>seatflow</c>）：
/// magic → 分块 base64 → gzip → payload JSON → SHA256 校验 → 版本与结构校验 → 座位格文本。
/// 只读文件、不触碰仓储；所有失败都归类为 <see cref="SeatingResultStatus"/>，不抛异常。
/// </summary>
public sealed class XlsxSeatingResultReader : ISeatingResultReader
{
    /// <summary>数据行起始行（第 1 行标题、第 2 行副标题、第 3 行留空）。</summary>
    private const int FirstDataRow = 4;

    /// <summary>读取分块时的最大扫描行数（防御畸形文件）。</summary>
    private const int MaxChunkRows = 5000;

    /// <inheritdoc />
    public SeatingResultParse Read(byte[] content)
    {
        try
        {
            return ReadCore(content);
        }
        catch (Exception)
        {
            // EPPlus 对损坏文件还会抛 OpenXmlPackageException / IOException 等
            return SeatingResultParse.Fail(SeatingResultStatus.Corrupted);
        }
    }

    private static SeatingResultParse ReadCore(byte[] content)
    {
        // xlsx = OOXML（zip）。不是 zip 说明根本不是本应用的产物（例如把 CSV 改了扩展名）
        if (content.Length < 4 || content[0] != (byte)'P' || content[1] != (byte)'K')
            return SeatingResultParse.Fail(SeatingResultStatus.NotSeatFlow);

        using var stream = new MemoryStream(content);
        using var package = new ExcelPackage(stream);

        var recoverySheet = package.Workbook.Worksheets
            .FirstOrDefault(w => w.Name == SeatingRecoveryConstants.SheetName);
        if (recoverySheet is null ||
            recoverySheet.Cells[1, 1].Text != SeatingRecoveryConstants.Magic)
        {
            return SeatingResultParse.Fail(SeatingResultStatus.NotSeatFlow);
        }

        var encoded = ReadChunks(recoverySheet);
        if (string.IsNullOrEmpty(encoded))
            return SeatingResultParse.Fail(SeatingResultStatus.Corrupted);

        string payloadJson;
        try
        {
            payloadJson = Encoding.UTF8.GetString(Decompress(Convert.FromBase64String(encoded)));
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException)
        {
            return SeatingResultParse.Fail(SeatingResultStatus.Corrupted);
        }

        var payload = SeatingRecoveryPayloadCodec.Deserialize(payloadJson);
        if (payload is null)
            return SeatingResultParse.Fail(SeatingResultStatus.Corrupted);

        var sha256 = SeatingRecoveryPayloadCodec.ComputePayloadSha256(payloadJson);
        if (!string.Equals(sha256, recoverySheet.Cells[2, 1].Text, StringComparison.OrdinalIgnoreCase))
            return SeatingResultParse.Fail(SeatingResultStatus.Corrupted);

        if (!string.Equals(MajorOf(payload.PayloadVersion), SeatingRecoveryConstants.SupportedMajor, StringComparison.Ordinal))
            return SeatingResultParse.Fail(SeatingResultStatus.UnsupportedVersion);

        // 只有网格/环形布局可按视觉网格回填；自由点布局在表里是一列坐标，无法还原
        if (!string.Equals(payload.Grid.LayoutType, nameof(LayoutType.Grid), StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(payload.Grid.LayoutType, nameof(LayoutType.Polar), StringComparison.OrdinalIgnoreCase))
        {
            return SeatingResultParse.Fail(SeatingResultStatus.UnsupportedLayout);
        }

        var seating = package.Workbook.Worksheets.FirstOrDefault(w => w.Name == "Seating");
        if (seating is null || !MatchesStructure(seating, payload.Grid))
            return SeatingResultParse.Fail(SeatingResultStatus.StructureChanged);

        var cellTexts = ReadCellTexts(seating, payload);
        return new SeatingResultParse
        {
            Status = SeatingResultStatus.Ok,
            Payload = payload,
            CellTexts = cellTexts,
            PayloadSha256 = sha256
        };
    }

    private static string ReadChunks(ExcelWorksheet sheet)
    {
        var builder = new StringBuilder();
        for (var row = 3; row < 3 + MaxChunkRows; row++)
        {
            var chunk = sheet.Cells[row, 1].Text;
            if (string.IsNullOrEmpty(chunk)) break;
            builder.Append(chunk);
        }
        return builder.ToString();
    }

    private static byte[] Decompress(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    private static string MajorOf(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return string.Empty;
        var dot = version.IndexOf('.');
        return dot < 0 ? version : version[..dot];
    }

    /// <summary>表格维度必须与载荷网格一致（行数 / 列数，含左右门标注列）。</summary>
    private static bool MatchesStructure(ExcelWorksheet sheet, RecoveryGrid grid)
    {
        var dimension = sheet.Dimension;

        // 0 座位（例如空环形会场）：表上只有表头，允许导入以还原"空会场 + 名单"
        if (grid.RowCount <= 0)
            return dimension is null || dimension.End.Row <= FirstDataRow - 1;

        if (grid.ColCount <= 0) return false;
        if (dimension is null) return false;

        var totalColumns = (grid.LeftMargin ? 1 : 0) + grid.ColCount + (grid.RightMargin ? 1 : 0);
        return dimension.End.Row == FirstDataRow - 1 + grid.RowCount
            && dimension.End.Column == totalColumns;
    }

    private static List<GridCellText> ReadCellTexts(ExcelWorksheet sheet, SeatingRecoveryPayload payload)
    {
        var grid = payload.Grid;
        var byPosition = new Dictionary<(int R, int C), RecoveryGridCell>();
        foreach (var cell in grid.Cells)
            byPosition[(cell.R, cell.C)] = cell;

        var teacherView = string.Equals(payload.Perspective,
            nameof(LayoutPerspective.TeacherView), StringComparison.OrdinalIgnoreCase);

        // 教师视角会把门标注列左右互换（ApplyPerspective），表上的"左列"对应学生视角的 RightMargin
        var leftMargin = (teacherView ? grid.RightMargin : grid.LeftMargin) ? 1 : 0;
        var result = new List<GridCellText>(byPosition.Count);

        // 按「表上位置」遍历，再映射回学生视角网格坐标（教师视角行序/列序均反转）
        for (var sheetRow = 1; sheetRow <= grid.RowCount; sheetRow++)
        {
            for (var sheetColumn = 1; sheetColumn <= grid.ColCount; sheetColumn++)
            {
                var r = teacherView ? grid.RowCount - sheetRow + 1 : sheetRow;
                var c = teacherView ? grid.ColCount - sheetColumn + 1 : sheetColumn;

                if (!byPosition.TryGetValue((r, c), out var cell) || cell.Kind != RecoveryGridCellKinds.Seat)
                    continue;

                var raw = sheet.Cells[FirstDataRow - 1 + sheetRow, leftMargin + sheetColumn].Text;
                int? markIndex = ZeroWidthMarkCodec.TryReadIndex(raw, out var index) ? index : null;
                result.Add(new GridCellText(r, c, cell.SeatId ?? string.Empty,
                    ZeroWidthMarkCodec.Strip(raw), markIndex));
            }
        }

        return result;
    }
}
