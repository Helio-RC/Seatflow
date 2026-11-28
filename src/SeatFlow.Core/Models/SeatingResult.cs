namespace SeatFlow.Core.Models;

/// <summary>恢复载荷解析结果分类。</summary>
public enum SeatingResultStatus
{
    /// <summary>解析成功，可继续 Prepare。</summary>
    Ok = 0,

    /// <summary>不是 SeatFlow 工作台导出的文件（无隐藏表或 magic 不匹配）。</summary>
    NotSeatFlow = 1,

    /// <summary>载荷损坏（base64 / gzip / JSON / 哈希校验失败）。</summary>
    Corrupted = 2,

    /// <summary>载荷主版本高于当前客户端支持。</summary>
    UnsupportedVersion = 3,

    /// <summary>表格结构（行数 / 列数 / 列偏移）与载荷网格不符。</summary>
    StructureChanged = 4,

    /// <summary>布局类型不支持恢复（自由布局）。</summary>
    UnsupportedLayout = 5
}

/// <summary>表格中的一个座位格文本（已剥离零宽标记）。</summary>
/// <param name="Row">学生视角行号（1 基）。</param>
/// <param name="Column">学生视角列号（1 基）。</param>
/// <param name="SeatId">对应座位 ID。</param>
/// <param name="Text">单元格文本（已剥离不可见字符，未 Trim）。</param>
/// <param name="MarkIndex">零宽标记下标（指向 <see cref="SeatingRecoveryPayload.Marks"/>），无标记为 null。</param>
public sealed record GridCellText(int Row, int Column, string SeatId, string Text, int? MarkIndex);

/// <summary>解析产物：状态 + 载荷 + 座位格文本。</summary>
public sealed class SeatingResultParse
{
    public SeatingResultStatus Status { get; init; } = SeatingResultStatus.Ok;

    public SeatingRecoveryPayload? Payload { get; init; }

    /// <summary>座位格文本，按行主序排列。</summary>
    public IReadOnlyList<GridCellText> CellTexts { get; init; } = [];

    /// <summary>载荷 JSON 的 SHA256（用于追溯与快照元数据）。</summary>
    public string? PayloadSha256 { get; init; }

    public static SeatingResultParse Fail(SeatingResultStatus status) => new() { Status = status };
}

/// <summary>导入模式：临时修改（仅内存）或导入数据（落盘快照）。</summary>
public enum SeatingResultMode
{
    Temporary = 0,
    Import = 1
}

/// <summary>会场落盘动作。</summary>
public enum SeatingVenueWrite
{
    /// <summary>本机不存在，需要写入。</summary>
    Write = 0,

    /// <summary>本机已存在且内容一致，跳过。</summary>
    Skip = 1,

    /// <summary>本机已存在但内容不同，不覆盖，仅告警。</summary>
    Conflict = 2
}

/// <summary>名单落盘动作。</summary>
public enum SeatingRosterWrite
{
    Write = 0,
    Skip = 1,

    /// <summary>本机存在但内容不同，写为副本。</summary>
    Copy = 2
}

/// <summary>回填过程中发现的问题类型。</summary>
public enum SeatingResultIssueKind
{
    /// <summary>单元格文本在名单里找不到。</summary>
    UnknownText = 0,

    /// <summary>名单内重名且无零宽标记可用，无法分辨。</summary>
    AmbiguousName = 1,

    /// <summary>同一学生出现在两个座位。</summary>
    DuplicateSeat = 2,

    /// <summary>单元格文本与导出时不同（用户改过表格）。</summary>
    TextDiffersFromExport = 3,

    /// <summary>本机会场与导出时内容不同，未覆盖。</summary>
    VenueConflict = 4,

    /// <summary>名单已写为副本。</summary>
    RosterCopied = 5
}

/// <summary>一条回填/落盘问题。</summary>
/// <param name="Kind">问题类型。</param>
/// <param name="SeatId">相关座位 ID（无座位上下文时为 null）。</param>
/// <param name="Text">单元格文本或相关描述。</param>
/// <param name="StudentNames">相关学生姓名（重名/重复分配时多个）。</param>
public sealed record SeatingResultIssue(
    SeatingResultIssueKind Kind,
    string? SeatId,
    string Text,
    IReadOnlyList<string> StudentNames);

/// <summary>导入计划：回填结果 + 落盘计划 + 问题清单（不写任何文件）。</summary>
public sealed class SeatingResultPlan
{
    /// <summary>可确定的座位分配（座位 ID → 学生 ID）。</summary>
    public Dictionary<string, string> Assignments { get; init; } = [];

    public IReadOnlyList<SeatingResultIssue> Issues { get; init; } = [];

    public SeatingVenueWrite VenueWrite { get; init; } = SeatingVenueWrite.Write;

    public SeatingRosterWrite RosterWrite { get; init; } = SeatingRosterWrite.Write;

    /// <summary>表格中的座位格总数。</summary>
    public int SeatCount { get; init; }

    /// <summary>导出时的分配条数（用于差异提示）。</summary>
    public int ExpectedCount { get; init; }
}

/// <summary>导入提交结果：实际生效的会场/名单标识与写入情况。</summary>
public sealed class SeatingResultCommit
{
    public string VenueId { get; init; } = string.Empty;
    public string VenueName { get; init; } = string.Empty;
    public string DatasetId { get; init; } = string.Empty;
    public string DatasetName { get; init; } = string.Empty;

    public bool VenueWritten { get; init; }
    public bool RosterWritten { get; init; }

    /// <summary>写入的快照 ID；临时修改模式为 null。</summary>
    public string? SnapshotId { get; init; }

    public IReadOnlyList<SeatingResultIssue> Issues { get; init; } = [];

    /// <summary>本次提交使用的模式（显式记录，避免用"快照是否为 null"反推）。</summary>
    public SeatingResultMode Mode { get; init; } = SeatingResultMode.Import;

    /// <summary>是否为临时（仅内存）结果。</summary>
    public bool IsTemporary => Mode == SeatingResultMode.Temporary;
}
