namespace SeatFlow.Core.Models;

/// <summary>
/// xlsx 恢复载荷：导出时把"重建工作区所需的一切"一并写进工作表，
/// 导入时据此还原会场、名单与座位结果。
/// 载荷一律由内存状态（当前布局 + 工作区学生）序列化而来，不读磁盘原文。
/// </summary>
public class SeatingRecoveryPayload
{
    /// <summary>载荷格式版本（主版本不兼容时拒绝导入）。</summary>
    public string PayloadVersion { get; set; } = SeatingRecoveryConstants.SupportedMajor + ".0";

    /// <summary>导出时的应用版本（仅用于展示与追溯）。</summary>
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>导出时间（本地时区）。</summary>
    public DateTime ExportedAt { get; set; } = DateTime.Now;

    /// <summary>导出视角（StudentView / TeacherView），导入时据此还原行列顺序。</summary>
    public string Perspective { get; set; } = nameof(LayoutPerspective.StudentView);

    /// <summary>会场载荷。</summary>
    public RecoveryVenue Venue { get; set; } = new();

    /// <summary>名单载荷。</summary>
    public RecoveryRoster Roster { get; set; } = new();

    /// <summary>视觉网格 → 座位映射（学生视角坐标）。</summary>
    public RecoveryGrid Grid { get; set; } = new();

    /// <summary>导出时的座位分配基线（座位 ID → 学生 ID），用于差异提示。</summary>
    public Dictionary<string, string> ExpectedAssignments { get; set; } = [];

    /// <summary>名单内重名学生的 ID 列表；单元格零宽标记按下标引用。</summary>
    public List<string> Marks { get; set; } = [];

    /// <summary>导出时的文案，用于识别"空座"等非人名的占位文本。</summary>
    public RecoveryTexts Texts { get; set; } = new();
}

/// <summary>会场载荷：标识、哈希与完整会场文件（含座位与障碍物）。</summary>
public class RecoveryVenue
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>按本机序列化口径重算的内容哈希（与写入后的 <c>VenueFile.ContentHash</c> 可比）。</summary>
    public string? ContentHash { get; set; }

    /// <summary>完整会场文件。</summary>
    public VenueFile File { get; set; } = new();
}

/// <summary>名单载荷：标识、哈希与完整名单文件（保留学生 ID 与身高/性别等字段）。</summary>
public class RecoveryRoster
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>按 Id 排序计算的名单哈希（与 <c>RosterFile.StudentsHash</c> 可比）。</summary>
    public string? StudentsHash { get; set; }

    /// <summary>完整名单文件。</summary>
    public RosterFile File { get; set; } = new();
}

/// <summary>视觉网格：把打印表上的行列坐标映射回座位 ID。</summary>
public class RecoveryGrid
{
    public string LayoutType { get; set; } = nameof(SeatFlow.Core.Models.LayoutType.Grid);

    /// <summary>视觉行数（含讲台行与过道行）。</summary>
    public int RowCount { get; set; }

    /// <summary>视觉列数（含过道列，不含左右门标注列）。</summary>
    public int ColCount { get; set; }

    /// <summary>是否存在左侧门标注列。</summary>
    public bool LeftMargin { get; set; }

    /// <summary>是否存在右侧门标注列。</summary>
    public bool RightMargin { get; set; }

    /// <summary>非空（座位/过道/讲台）格子；空白格不记录。</summary>
    public List<RecoveryGridCell> Cells { get; set; } = [];
}

/// <summary>视觉网格中的一个格子（<see cref="R"/>/<see cref="C"/> 均为 1 基、学生视角）。</summary>
public class RecoveryGridCell
{
    public int R { get; set; }
    public int C { get; set; }

    /// <summary>seat / aisle / podium 之一。</summary>
    public string Kind { get; set; } = RecoveryGridCellKinds.Seat;

    /// <summary>座位 ID（仅 kind = seat）。</summary>
    public string? SeatId { get; set; }
}

/// <summary>网格格子类型常量。</summary>
public static class RecoveryGridCellKinds
{
    public const string Seat = "seat";
    public const string Aisle = "aisle";
    public const string Podium = "podium";
}

/// <summary>导出时使用的文案，供导入端识别空座等占位文本。</summary>
public class RecoveryTexts
{
    public string Unassigned { get; set; } = "未分配";
    public string Podium { get; set; } = "讲台";
}

/// <summary>恢复载荷在 xlsx 中的存放约定。</summary>
public static class SeatingRecoveryConstants
{
    /// <summary>隐藏工作表名称。</summary>
    public const string SheetName = "seatflow";

    /// <summary>首格 magic，用于判定"这是 SeatFlow 工作台产物"。</summary>
    public const string Magic = "SEATFLOW-RECOVERY-1";

    /// <summary>分块大小（避开 Excel 单元格 32767 字符上限）。</summary>
    public const int ChunkSize = 30000;

    /// <summary>支持的载荷主版本。</summary>
    public const string SupportedMajor = "1";

    /// <summary>批注作者。</summary>
    public const string CommentAuthor = "SeatFlow";
}
