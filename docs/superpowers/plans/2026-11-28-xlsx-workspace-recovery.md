# 从工作台 xlsx 产物恢复重建工作区 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让工作台导出的 xlsx 自带可恢复载荷，并新增「导入结果」入口：解析 → 三选弹窗（临时修改 / 导入数据 / 取消）→ 重建工作区内存并按需补写会场、名单与快照。

**Architecture:** 导出侧在 `Seating` 表之外写一个隐藏工作表 `seatflow`（magic + 分块 `base64(gzip(payload))`），载荷由内存中的 `_currentLayout` 与 `_currentWorkspace.Students` 序列化而来；导入侧由 Infrastructure 的 `XlsxSeatingResultReader` 解析成 `SeatingResultParse`，Application 层 `Prepare`（按表格文本回填、分类问题、算落盘计划）与 `Commit`（写文件 + 写快照 + 设置工作区），Presentation 层只负责弹窗与状态落地。

**Tech Stack:** .NET 10 / EPPlus 8.7.2 / System.Text.Json / CommunityToolkit.Mvvm / xUnit v3（Core、Application、Infrastructure）+ Avalonia.Headless（Presentation）。

**Spec:** `docs/superpowers/specs/2026-11-28-xlsx-workspace-recovery-design.md`

## Global Constraints

- 语言：对话、代码注释、文档一律中文；测试名可用中文（Presentation 项目惯例）或英文（Infrastructure 项目惯例）。
- 载荷可见性：`seatflow` 工作表必须 `Hidden`；`Metadata` 工作表在布局导出路径上**不再存在**；`Seating` 表结构与打印设置不动。
- 分块：单格 ≤ **30000** 字符；magic 固定为 `SEATFLOW-RECOVERY-1`。
- 保真口径：语义级。写盘一律走既有 `SaveAsync`，写完回读哈希比对；**不做** raw 读写接口、**不保证**文件字节相同。
- 会场永不覆盖：缺失才写、哈希一致跳过、内容不同则只告警。
- 名单内容不同 → 写副本，名称后缀 `" (导入)"`，新 ID 用 `Guid.NewGuid().ToString("N")[..8]`。
- 快照 `venueFile`/`venueHash` 必须来自 `_currentLayout` 序列化，**不得**再读 `_venueRepo.GetRawVenueFileAsync`。
- 零宽标记：`U+2063` + 12 位二进制（`U+200B`=0 / `U+2060`=1）+ `U+2063`；只用于名单内重名的学生；任何持久化文本写入前必须剥离。
- 长任务超时沿用 `SafeExecuteAsync(Func<CancellationToken,Task>, TimeSpan, title)`，导入超时取 `TimeSpan.FromSeconds(30)`（远小于 Watchdog 45s）。
- i18n 只能通过 `python3 scripts/i18n.py add KEY --zh "中" --en "EN"` 新增，禁止手改 `.resx`。
- 不新增应用数据文件类型，`src/SeatFlow.Infrastructure/Migration/file_versions.json` 不改。

## Review Focus

以下五类输入是本功能"没写进任务测试却极可能踩到"的，各自在所属任务里都安排了测试，实现时不得绕过：

1. **带不可见字符/全角空格的姓名**（用户从网页、Word 复制后重打）：预期仍能匹配到学生，而不是被判成"未知姓名"。
2. **教师视角产物**（行序反转、列左右镜像、门标注换侧）：预期回填到与导出时相同的座位，而不是整体错位。
3. **名单里三人同名、只有一个格带零宽标记**：预期带标记者正常入座，其余同名者进未分配并告警，不误配。
4. **载荷缺失或损坏**（隐藏表被删、另存为 CSV、Excel"文档检查器"清理隐藏内容、分块被截断）：预期给出明确拒绝文案，不抛异常、不写任何文件。
5. **写盘失败**（会场目录只读 / 磁盘满）：预期不产生半个文件、不损坏已有会场，错误信息可读。

---

### Task 1: Core 载荷模型与导出单元标识

**Files:**
- Create: `src/SeatFlow.Core/Models/SeatingRecoveryPayload.cs`
- Create: `src/SeatFlow.Core/Models/SeatingResult.cs`
- Create: `src/SeatFlow.Core/Interfaces/ISeatingResultReader.cs`
- Modify: `src/SeatFlow.Core/Models/LayoutSeatingExportModel.cs`（`ExportCell` + 三条构建分支）
- Modify: `src/SeatFlow.Core/Models/ExportOptions.cs`（新增 `Recovery`）
- Test: `tests/SeatFlow.Core.Tests/Models/LayoutSeatingExportModelTests.cs`（追加用例）

**Interfaces:**
- Consumes: 无（起点）
- Produces:
  - `ExportCell.SeatId` / `ExportCell.StudentId`（`string?`）
  - `ExportOptions.Recovery`（`SeatingRecoveryPayload?`，默认 `null`）
  - `SeatingRecoveryPayload`：`PayloadVersion`(="1.0")、`AppVersion`、`ExportedAt`、`Perspective`、`Venue`(`RecoveryVenue`)、`Roster`(`RecoveryRoster`)、`Grid`(`RecoveryGrid`)、`ExpectedAssignments`(`Dictionary<string,string>`)、`Marks`(`List<string>`)、`Texts`(`RecoveryTexts`)
  - `RecoveryVenue { Id, Name, ContentHash, File(VenueFile) }`、`RecoveryRoster { Id, Name, StudentsHash, File(RosterFile) }`
  - `RecoveryGrid { LayoutType, RowCount, ColCount, LeftMargin(bool), RightMargin(bool), Cells(List<RecoveryGridCell>) }`、`RecoveryGridCell { R, C, Kind, SeatId }`、`RecoveryTexts { Unassigned, Podium }`
  - `SeatingRecoveryConstants { SheetName="seatflow", Magic="SEATFLOW-RECOVERY-1", ChunkSize=30000, SupportedMajor="1" }`
  - `SeatingResultStatus { Ok, NotSeatFlow, Corrupted, UnsupportedVersion, StructureChanged }`
  - `SeatingResultParse { Status, Payload, CellTexts, PayloadSha256 }`、`GridCellText(int Row, int Column, string SeatId, string Text, int? MarkIndex)`
  - `SeatingResultMode { Temporary, Import }`、`SeatingVenueWrite { Write, Skip, Conflict }`、`SeatingRosterWrite { Write, Skip, Copy }`
  - `SeatingResultIssueKind { UnknownText, AmbiguousName, DuplicateSeat, TextDiffersFromExport, VenueConflict, RosterCopied }`、`SeatingResultIssue(Kind, SeatId, Text, StudentNames)`
  - `SeatingResultPlan { Assignments, Issues, VenueWrite, RosterWrite, SeatCount, ExpectedCount }`
  - `SeatingResultCommit { VenueId, VenueName, DatasetId, DatasetName, VenueWritten, RosterWritten, SnapshotId, Issues }` + `IsTemporary`
  - `ISeatingResultReader.Read(byte[] content)` → `SeatingResultParse`

- [ ] **Step 1: 写失败测试**

```csharp
// tests/SeatFlow.Core.Tests/Models/LayoutSeatingExportModelTests.cs 追加
[Fact]
public void FromLayout_Grid_FillsSeatAndStudentIdsOnCells()
{
    var layout = new ClassroomLayoutDefinition
    {
        LayoutType = LayoutType.Grid,
        Metadata = new GridLayoutMetadata { Rows = 1, Columns = 2, HasPodium = false },
        Seats = [new GridSeat { Id = "s1", Row = 1, Column = 1 }, new GridSeat { Id = "s2", Row = 1, Column = 2 }]
    };
    var model = LayoutSeatingExportModel.FromLayout(
        layout, new() { ["s1"] = "stu-1" }, new() { ["stu-1"] = "张三" });

    var seatCells = model.Rows.SelectMany(r => r.Cells).Where(c => c.IsSeat).ToList();
    seatCells.Select(c => c.SeatId).Should().Equal("s1", "s2");
    seatCells.Select(c => c.StudentId).Should().Equal("stu-1", null);
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Core.Tests --filter "FullyQualifiedName~LayoutSeatingExportModelTests"`
Expected: 编译失败（`ExportCell` 无 `SeatId`/`StudentId`）

- [ ] **Step 3: 实现模型**

`ExportCell` 增 `public string? SeatId { get; set; }`、`public string? StudentId { get; set; }`；`BuildGrid`/`BuildPolar`/`BuildFreeform` 里三处 `new ExportCell { IsSeat = true, ... }` 分别补 `SeatId = seat.Id` 与命中时的 `StudentId = sid`（未命中为 `null`）。新建 `SeatingRecoveryPayload.cs`（模型 + `SeatingRecoveryConstants`）、`SeatingResult.cs`（上述结果 DTO）、`ISeatingResultReader.cs`；`ExportOptions` 增 `public SeatingRecoveryPayload? Recovery { get; set; }`。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/SeatFlow.Core.Tests --filter "FullyQualifiedName~LayoutSeatingExportModelTests"`
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Core tests/SeatFlow.Core.Tests
git commit -m "feat(core): 导出单元携带座位/学生 ID，新增恢复载荷与结果模型"
```

---

### Task 2: 抽出会场/名单哈希共用算法

**Files:**
- Modify: `src/SeatFlow.Infrastructure/Utils/ContentHashHelper.cs`
- Modify: `src/SeatFlow.Infrastructure/Providers/JsonVenueRepository.cs:71-82`、`:237-246`
- Modify: `src/SeatFlow.Infrastructure/Providers/JsonStudentDatasetRepository.cs:46-88`
- Test: `tests/SeatFlow.Infrastructure.Tests/Services/ContentHashHelperTests.cs`（新建）

**Interfaces:**
- Consumes: Task 1 无依赖
- Produces:
  - `ContentHashHelper.VenueSerializerOptions`（`JsonSerializerOptions`，indented + camelCase + `SeatJsonConverter`）
  - `ContentHashHelper.RosterSerializerOptions`（indented + camelCase）
  - `ContentHashHelper.ComputeVenueContentHash(VenueFile venueFile)` → `string`（与 `JsonVenueRepository.SaveAsync` 首次序列化口径一致，调用前 `ContentHash` 应为 `null`）
  - `ContentHashHelper.ComputeRosterStudentsHash(IReadOnlyList<Student> students)` → `string`（按 `Id` 排序 + `RosterSerializerOptions` 序列化后 SHA256）
  - `ContentHashHelper.RosterWriteOptions`（供仓储写盘复用同一份 options）

- [ ] **Step 1: 写失败测试**

```csharp
// tests/SeatFlow.Infrastructure.Tests/Services/ContentHashHelperTests.cs
[Fact]
public void ComputeVenueContentHash_MatchesRepositorySaveHash()
{
    var layout = new ClassroomLayoutDefinition
    {
        Id = "v1", Name = "教室",
        Seats = [new GridSeat { Id = "s1", Row = 1, Column = 1 }],
        Metadata = new GridLayoutMetadata { Rows = 1, Columns = 1, HasPodium = false }
    };
    var expected = JsonSerializer.Serialize(
        new VenueFile { Version = FileVersionInfo.GetCurrentVersion("venue"), VenueId = "v1", Layout = layout },
        ContentHashHelper.VenueSerializerOptions);

    var actual = ContentHashHelper.ComputeVenueContentHash(
        new VenueFile { Version = FileVersionInfo.GetCurrentVersion("venue"), VenueId = "v1", Layout = layout });

    actual.Should().Be(ContentHashHelper.ComputeSha256(expected));
}

[Fact]
public void ComputeRosterStudentsHash_IsOrderIndependent()
{
    var a = new Student { Id = "b", Name = "乙" };
    var b = new Student { Id = "a", Name = "甲" };
    ContentHashHelper.ComputeRosterStudentsHash([a, b])
        .Should().Be(ContentHashHelper.ComputeRosterStudentsHash([b, a]));
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Infrastructure.Tests --filter "FullyQualifiedName~ContentHashHelperTests"`
Expected: 编译失败（方法不存在）

- [ ] **Step 3: 实现**

`ContentHashHelper` 增加两个静态 options（把 `JsonVenueRepository.SerializerOptions` 与 `JsonStudentDatasetRepository.WriteOptions` 的内容搬进来，后者保留 `WriteIndented`）与两个计算方法；两个仓储改为引用 `ContentHashHelper.*Options`，行为不变（仓储内 `SerializerOptions`/`WriteOptions` 字段删除，改用共享字段）。

- [ ] **Step 4: 运行确认通过（含既有仓储回归）**

Run: `dotnet test tests/SeatFlow.Infrastructure.Tests`
Expected: 全绿（原有用例的哈希断言不变）

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Infrastructure tests/SeatFlow.Infrastructure.Tests
git commit -m "refactor(infra): 抽出会场/名单哈希共用算法，供导出端与落盘端复用"
```

---

### Task 3: 导出侧写入恢复载荷、零宽标记与批注

**Files:**
- Create: `src/SeatFlow.Infrastructure/Utils/ZeroWidthMarkCodec.cs`
- Create: `src/SeatFlow.Infrastructure/Serialization/SeatingRecoveryPayloadCodec.cs`
- Modify: `src/SeatFlow.Infrastructure/Exporters/ExcelSeatingExporter.cs:67-234`
- Modify: `src/SeatFlow.Core/Models/ExportTexts.cs`（新增 `RecoveryComment`，默认中文文案）
- Test: `tests/SeatFlow.Infrastructure.Tests/Exporters/ExcelSeatingRecoveryExportTests.cs`（新建）

**Interfaces:**
- Consumes: `SeatingRecoveryPayload`、`SeatingRecoveryConstants`、`ExportOptions.Recovery`（Task 1）
- Produces:
  - `ZeroWidthMarkCodec.Append(string text, int index)` → `string`；`ZeroWidthMarkCodec.Strip(string text)` → `string`；`ZeroWidthMarkCodec.TryReadIndex(string text, out int index)` → `bool`
  - `SeatingRecoveryPayloadCodec.Serialize(SeatingRecoveryPayload payload)` → `string`（compact camelCase，含 `SeatJsonConverter`）
  - `SeatingRecoveryPayloadCodec.Deserialize(string json)` → `SeatingRecoveryPayload?`
  - `SeatingRecoveryPayloadCodec.ComputePayloadSha256(string payloadJson)` → `string`
  - `ExcelSeatingExporter.BuildLayoutWorkbook` 私有方法签名不变；行为新增：写 `seatflow` 表、删 `Metadata` 表、A2 批注、重名格标记

- [ ] **Step 1: 写失败测试**

```csharp
// tests/SeatFlow.Infrastructure.Tests/Exporters/ExcelSeatingRecoveryExportTests.cs
private static SeatingRecoveryPayload CreatePayload() => new()
{
    Venue = new RecoveryVenue { Id = "v1", Name = "教室", ContentHash = "h",
        File = new VenueFile { VenueId = "v1", Layout = new ClassroomLayoutDefinition { Id = "v1", Name = "教室" } } },
    Roster = new RecoveryRoster { Id = "d1", Name = "一班", StudentsHash = "s",
        File = new RosterFile { Description = "一班", Students = [
            new Student { Id = "stu-1", Name = "张三" }, new Student { Id = "stu-2", Name = "张三" }, new Student { Id = "stu-3", Name = "李四" }] } },
    Marks = ["stu-1", "stu-2"],
    ExpectedAssignments = new() { ["s1"] = "stu-1" }
};

[Fact]
public async Task ExportLayout_WritesHiddenSeatflowSheetAndNoMetadataSheet()
{
    var model = new LayoutSeatingExportModel { LayoutName = "教室", LayoutType = LayoutType.Grid,
        Rows = [new ExportRow { Cells = [new ExportCell { IsSeat = true, SeatId = "s1", StudentId = "stu-1", Text = "张三" }] }] };
    var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
    try
    {
        await new ExcelSeatingExporter(Substitute.For<ILogger<ExcelSeatingExporter>>())
            .ExportLayoutAsync(model, path, new ExportOptions { IncludeMetadata = true, Recovery = CreatePayload() });

        using var p = new ExcelPackage(new FileInfo(path));
        p.Workbook.Worksheets.Should().NotContain(w => w.Name == "Metadata");
        var sheet = p.Workbook.Worksheets.Single(w => w.Name == SeatingRecoveryConstants.SheetName);
        sheet.Hidden.Should().Be(eWorkSheetHidden.Hidden);
        sheet.Cells[1, 1].Text.Should().Be(SeatingRecoveryConstants.Magic);
        sheet.Cells[2, 1].Text.Should().Be(SeatingRecoveryPayloadCodec.ComputePayloadSha256(
            SeatingRecoveryPayloadCodec.Serialize(CreatePayload())));
        sheet.Cells[3, 1].Text.Length.Should().BeLessThanOrEqualTo(SeatingRecoveryConstants.ChunkSize);
    }
    finally { File.Delete(path); }
}

[Fact]
public async Task ExportLayout_MarksOnlyDuplicateNamesInCells()
{
    // model 一行三格：张三(stu-1) / 张三(stu-2) / 李四(stu-3)；payload.Marks = ["stu-1","stu-2"]
    // 导出后读回 Seating 表数据行：
    cells[0].Text.Should().NotBe("张三");
    ZeroWidthMarkCodec.Strip(cells[0].Text).Should().Be("张三");
    ZeroWidthMarkCodec.TryReadIndex(cells[0].Text, out var i0).Should().BeTrue();
    i0.Should().Be(0);
    ZeroWidthMarkCodec.TryReadIndex(cells[1].Text, out var i1).Should().BeTrue();
    i1.Should().Be(1);
    cells[2].Text.Should().Be("李四");
}

[Fact]
public async Task ExportLayout_AddsHintCommentOnSecondRow()
{
    using var p = new ExcelPackage(new FileInfo(path));
    p.Workbook.Worksheets["Seating"].Cells[2, 1].Comment.Should().NotBeNull();
    p.Workbook.Worksheets["Seating"].Cells[2, 1].Comment!.Text.Should().Contain("剪切");
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Infrastructure.Tests --filter "FullyQualifiedName~ExcelSeatingRecoveryExportTests"`
Expected: 编译失败（`ZeroWidthMarkCodec`/`SeatingRecoveryPayloadCodec` 不存在）

- [ ] **Step 3: 实现**

`ZeroWidthMarkCodec`：`Append` 在文本尾部追加 `U+2063` + 12 位 bit 字符 + `U+2063`；`Strip` 用正则 `[\u200B\u2060\u2063]` 移除；`TryReadIndex` 在 `SeatingRecoveryPayloadCodec` 里按同一约定解析。
`SeatingRecoveryPayloadCodec`：options = `WriteIndented=false` + camelCase + `SeatJsonConverter`；`Serialize` 后 gzip 由导出器做。
`ExcelSeatingExporter.BuildLayoutWorkbook`：`options.Recovery is { } p` 时——① 遍历 `model.Rows` 的座位格，按 `StudentId` 在 `p.Roster.File.Students` 里查姓名出现次数 >1 则 `ZeroWidthMarkCodec.Append(text, p.Marks.IndexOf(studentId))`；② `IncludeMetadata` 时写 `seatflow` 表（magic / sha256 / `base64(gzip(json))` 按 `ChunkSize` 切块到 A3 起，`sheet.Hidden = eWorkSheetHidden.Hidden`）；③ `ws.Cells[2,1].AddComment(Resources-comment-text, "SeatFlow")`；④ 删除 `BuildMetadataSheet` 调用（`BuildPlanWorkbook` 路径不动）。批注文案用 `ExportTexts` 新增属性 `RecoveryComment`（默认中文，UI 层注入本地化文案），不再新建资源依赖。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/SeatFlow.Infrastructure.Tests --filter "FullyQualifiedName~ExcelSeating"`
Expected: PASS（含既有 `ExcelSeatingExporterTests`）

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Infrastructure tests/SeatFlow.Infrastructure.Tests
git commit -m "feat(export): xlsx 写入隐藏恢复载荷、重名零宽标记与第二行批注"
```

---

### Task 4: xlsx 恢复载荷解析器

**Files:**
- Create: `src/SeatFlow.Infrastructure/Readers/XlsxSeatingResultReader.cs`
- Test: `tests/SeatFlow.Infrastructure.Tests/Readers/XlsxSeatingResultReaderTests.cs`（新建）

**Interfaces:**
- Consumes: `ISeatingResultReader`、`SeatingResultStatus`、`GridCellText`（Task 1）；`ZeroWidthMarkCodec`、`SeatingRecoveryPayloadCodec`（Task 3）
- Produces: `XlsxSeatingResultReader : ISeatingResultReader`（无状态、线程安全；`Read(byte[])` 同步）

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public void Read_RoundTripsExport()
{
    var parse = ReadFromExport(CreateExportBytes(/* Task 3 的夹具 */));
    parse.Status.Should().Be(SeatingResultStatus.Ok);
    parse.Payload!.ExpectedAssignments.Should().ContainKey("s1");
    parse.CellTexts.Should().ContainSingle(c => c.SeatId == "s1" && c.Text == "张三");
}

[Fact]
public void Read_PlainStudentXlsx_ReturnsNotSeatFlow()
[Fact]
public void Read_TruncatedChunk_ReturnsCorrupted()
[Fact]
public void Read_UnknownMajorVersion_ReturnsUnsupportedVersion()   // payloadVersion = "2.0"
[Fact]
public void Read_RowCountMismatch_ReturnsStructureChanged()        // 删掉一行数据
[Fact]
public void Read_DuplicateNameCell_ReportsMarkIndex()              // 张三格 → MarkIndex == 0
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Infrastructure.Tests --filter "FullyQualifiedName~XlsxSeatingResultReaderTests"`
Expected: 编译失败（类型不存在）

- [ ] **Step 3: 实现**

`Read` 流程：`new ExcelPackage(stream)` → 找 `SeatingRecoveryConstants.SheetName` 与 magic（缺失 → `NotSeatFlow`）→ 拼接 A3 起分块 → base64/gzip/JSON（任一异常 → `Corrupted`）→ `payloadVersion` 主版本校验（→ `UnsupportedVersion`）→ 校验 `Seating` 表结构：数据自**第 4 行**起，列起点 `1 + (Grid.LeftMargin ? 1 : 0)`，可用数据列数 = `Grid.ColCount`，数据行数 = `Grid.RowCount`；三者与实际不符 → `StructureChanged`（`Grid.RightMargin` 只用于校验总列数）→ 逐格按 `grid.cells` 定位：`Kind=="seat"` 时取该格文本，`Strip` 后得 `Text`、`TryReadIndex` 得 `MarkIndex`，产出 `GridCellText`。
**视角还原**：`payload.Perspective == "TeacherView"` 时，表上的第 `r` 行第 `c` 列对应网格的 `R = RowCount - r + 1`、`C = ColCount - c + 1`；`StudentView` 时恒等。`GridCellText.SeatId` 取还原后网格单元的 `SeatId`。所有 EPPlus 异常就地转 `Corrupted`，**不得**抛出未处理异常。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/SeatFlow.Infrastructure.Tests --filter "FullyQualifiedName~XlsxSeatingResultReaderTests"`
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Infrastructure tests/SeatFlow.Infrastructure.Tests
git commit -m "feat(import): 新增 xlsx 恢复载荷解析器（含拒绝分类）"
```

---

### Task 5: 门面导出路径接上载荷

**Files:**
- Modify: `src/SeatFlow.Application/Services/ApplicationFacade.cs:385-454`（两条导出方法 + 新增私有构建方法）
- Test: `tests/SeatFlow.Application.Tests/Services/SeatingResultExportTests.cs`（新建）

**Interfaces:**
- Consumes: `SeatingRecoveryPayload`/`RecoveryVenue`/`RecoveryRoster`/`RecoveryGrid`（Task 1）、`ContentHashHelper.ComputeVenueContentHash/ComputeRosterStudentsHash`（Task 2）、`ExcelSeatingExporter`（Task 3）
- Produces: `ApplicationFacade.BuildRecoveryPayload(ClassroomLayoutDefinition layout, SeatingWorkspace workspace)` → `SeatingRecoveryPayload`（`internal static` 以便测试）；导出两条方法都在 `layout != null` 时给 `options.Recovery` 赋值

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public async Task ExportSeatingPlan_WritesPayloadFromMemoryState()
{
    // 用内存 workspace + layout（不使用仓储），导出到临时 xlsx
    // 断言：隐藏表存在；反序列化出的 payload.Venue.File.Layout.Seats.Count == layout.Seats.Count
    //       payload.Roster.File.Students.Select(s => s.Id) 与 workspace.Students 一致
    //       payload.ExpectedAssignments 与 workspace.BuildSeatingPlan().Assignments 一致
    //       payload.Grid.Cells.Count(c => c.Kind == "seat") == 座位数
}

[Fact]
public async Task ExportSeatingPlan_DoesNotReadVenueRepository()
{
    // venueRepo 未配置任何 LoadAsync/GetRawVenueFileAsync 返回值（Substitute 默认 null）
    // 断言导出仍成功且 payload 非空 → 证明没有读磁盘
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Application.Tests --filter "FullyQualifiedName~SeatingResultExportTests"`
Expected: FAIL（payload 为 null）

- [ ] **Step 3: 实现**

`BuildRecoveryPayload`：`VenueFile { Version = FileVersionInfo.GetCurrentVersion("venue"), VenueId = layout.Id, Layout = layout }` → `ComputeVenueContentHash`；`RosterFile { Version = FileVersionInfo.GetCurrentVersion("roster"), Description = 数据集名, Students = workspace.Students.ToList() }` → `ComputeRosterStudentsHash`；`Grid` 由 `LayoutSeatingExportModel.FromLayout(...)`（**视角应用前**的学生视角模型）遍历得到 `(r, c)`：座位/过道/讲台/空白，与 `ExcelSeatingExporter` 的视觉网格一一对应；`RowCount = model.Rows.Count`、`ColCount = model.Rows.Max(r => r.Cells.Count)`、`LeftMargin = model.HasLeftMargin`、`RightMargin = model.HasRightMargin`；`Marks` = 名单内姓名重复的学生 ID（按 `Students` 顺序）；`Texts` 取 `options.Texts.Unassigned/Podium`。数据集名从 `_currentDatasetId` 经 `_datasetRepo.ListAsync` 查（取不到则用空串，不影响恢复）。两条导出方法在 `layout != null` 分支里 `options.Recovery = BuildRecoveryPayload(layout, workspace)`；`layout == null` 不赋值。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/SeatFlow.Application.Tests --filter "FullyQualifiedName~SeatingResultExportTests"`
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Application tests/SeatFlow.Application.Tests
git commit -m "feat(export): 门面按内存状态构建 xlsx 恢复载荷"
```

---

### Task 6: 门面 Parse / Prepare / Commit 与快照数据源修正

**Files:**
- Modify: `src/SeatFlow.Application/Interfaces/IApplicationFacade.cs`（新增 4 个方法）
- Modify: `src/SeatFlow.Application/Services/ApplicationFacade.cs`（导入三步 + `CreateSnapshotAsync` 数据源 + `SaveImportedResultAsync`）
- Modify: `src/SeatFlow.Application/Services/ServiceCollectionExtensions.cs`（注册 `ISeatingResultReader`）
- Test: `tests/SeatFlow.Application.Tests/Services/SeatingResultImportTests.cs`（新建）

**Interfaces:**
- Consumes: `ISeatingResultReader`（Task 4）、Task 1 的全部 DTO、Task 2 的哈希方法
- Produces（`IApplicationFacade` 新成员，签名固定）:
  - `Task<SeatingResultParse> ParseSeatingResultAsync(byte[] content, CancellationToken ct = default)`
  - `Task<SeatingResultPlan> PrepareSeatingResultAsync(SeatingResultParse parse, CancellationToken ct = default)`
  - `Task<SeatingResultCommit> CommitSeatingResultAsync(SeatingResultParse parse, SeatingResultPlan plan, SeatingResultMode mode, CancellationToken ct = default)`
  - `Task<SeatingResultCommit?> SaveImportedResultAsync(CancellationToken ct = default)`

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public async Task Prepare_MatchesByVisibleText_AndIgnoresInvisibleChars()
{
    // 单元格文本 "张\u200B三"（含零宽）与 " 李四 "（前后空格）
    plan.Assignments.Should().HaveCount(2);
    plan.Issues.Should().NotContain(i => i.Kind == SeatingResultIssueKind.UnknownText);
}

[Fact]
public async Task Prepare_TeacherViewExport_AssignsSameSeats()
{
    // 同一 workspace 分别以 StudentView / TeacherView 导出同一载荷
    teacherPlan.Assignments.Should().BeEquivalentTo(studentPlan.Assignments);
}

[Fact]
public async Task Prepare_DuplicateNamesWithMark_AssignsMarkedOnly()
{
    // 名单三人同名「张三」(stu-1/2/3)，Marks=["stu-1","stu-2"]；
    // 网格：A1 张三+标记0、A2 张三+标记1、A3 张三（无标记）
    // → stu-1 坐 A1、stu-2 坐 A2；stu-3 未分配 + AmbiguousName（座位 A3 留空）
    plan.Assignments.Should().HaveCount(2);
    plan.Issues.Should().ContainSingle(i => i.Kind == SeatingResultIssueKind.AmbiguousName)
        .Which.StudentNames.Should().ContainSingle().Which.Should().Be("张三");
}

[Fact]
public async Task Prepare_DuplicateNames_WithoutMark_LeavesBothUnassigned()
[Fact]
public async Task Prepare_UnknownName_ReportsUnknownText()
[Fact]
public async Task Prepare_SameStudentTwice_KeepsFirstSeatAndReportsDuplicate()
[Fact]
public async Task Prepare_EmptyGrid_ProducesNoAssignments()
[Fact]
public async Task Commit_Temporary_WritesNoFiles()          // venueRepo/datasetRepo 零 Received
[Fact]
public async Task Commit_Import_WritesMissingVenueAndRoster_ThenSnapshot()
{
    await venueRepo.Received(1).SaveAsync("v1", Arg.Any<ClassroomLayoutDefinition>(), Arg.Any<CancellationToken>());
    await datasetRepo.Received(1).SaveAsync("d1", "一班", Arg.Any<List<Student>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    snapshotRepo.ReceivedCalls().Should().ContainSingle();      // 仅一条快照，且 Metadata 含 importedFrom
}

[Fact]
public async Task Commit_Import_VenueHashMismatch_DoesNotOverwriteAndSnapshotUsesPayloadHash()
{
    await venueRepo.DidNotReceive().SaveAsync("v1", Arg.Any<ClassroomLayoutDefinition>(), Arg.Any<CancellationToken>());
    commit.Issues.Should().Contain(i => i.Kind == SeatingResultIssueKind.VenueConflict);
    savedSnapshot.Metadata["venueHash"].Should().Be(payload.Venue.ContentHash);
}

[Fact]
public async Task Commit_Import_VenueWriteFails_KeepsExistingFileAndThrowsReadableError()
{
    // venueRepo.SaveAsync 抛 IOException
    var act = () => facade.CommitSeatingResultAsync(parse, plan, SeatingResultMode.Import);
    await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*会场*");
    await snapshotRepo.DidNotReceive().SaveAsync(Arg.Any<SeatingSnapshot>(), Arg.Any<CancellationToken>());
}

[Fact]
public async Task Commit_Import_RosterHashMismatch_WritesCopyWithNewIdAndSuffix()
{
    await datasetRepo.Received(1).SaveAsync(Arg.Is<string>(id => id != "d1"),
        Arg.Is<string>(n => n.EndsWith(" (导入)")), Arg.Any<List<Student>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
}

[Fact]
public async Task CreateSnapshotAsync_EmbedsVenueFileFromCurrentLayout()
{
    // 仓储里没有该会场文件（GetRawVenueFileAsync 返回 null）
    // → 快照 Metadata["venueFile"] 仍非空，且 venueHash 与 ContentHashHelper 计算结果一致
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Application.Tests --filter "FullyQualifiedName~SeatingResultImportTests"`
Expected: 编译失败（接口新方法不存在）

- [ ] **Step 3: 实现**

- `ParseSeatingResultAsync`：委托 `ISeatingResultReader.Read`。
- `PrepareSeatingResultAsync`：文本清洗（`Trim()` + `Replace('\u3000',' ')` + 剥零宽）→ 匹配规则按 spec §6.2（MarkIndex 命中优先；唯一候选分配；0 候选 `UnknownText`；多候选 `AmbiguousName`；重复分配 `DuplicateSeat` 保留行主序第一个）；与 `ExpectedAssignments` 比对产生 `TextDiffersFromExport`；会场/名单落盘计划：读 `_venueRepo.GetContentHashAsync` / `_datasetRepo` 列表 + 哈希比对决定 `Write/Skip/Conflict` 与 `Write/Skip/Copy`。
- `CommitSeatingResultAsync`：`Temporary` 只设 `_currentWorkspace`（`CloneSeatsForWorkspace(payload 会场座位)` + `ApplySnapshotAssignments`）、`_currentLayout`、`_currentDatasetId`；`Import` 先按计划写文件（会场 `SaveAsync`，名单 `SaveAsync`/副本），回读哈希比对（不等则加 `VenueConflict`/`RosterCopied` 类告警），再写快照；保留 `_importedPayload` 供 `SaveImportedResultAsync` 复用。
- 快照 `Metadata` 增加 `importedFrom`（`{ fileName, exportedAt, payloadSha256, venueName, datasetName }`），`Description` 用 `Resources`/调用方传入文案。
- 写盘失败收口：任何一个 `SaveAsync` 抛异常 → 不写快照、包装成带"会场"/"名单"上下文的 `InvalidOperationException` 抛出（由 UI 层统一提示）。
- `CreateSnapshotAsync`：`venueFile` 改为 `JsonSerializer.Serialize(new VenueFile { Version=…, VenueId=_currentLayout.Id, Layout=_currentLayout }, ContentHashHelper.VenueSerializerOptions)` 计算 `venueHash`；仅当 `_currentLayout == null` 时才回退读仓储。
- `ServiceCollectionExtensions`：`services.AddSingleton<ISeatingResultReader, XlsxSeatingResultReader>()`。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/SeatFlow.Application.Tests`
Expected: 全绿（含既有 `ApplicationFacadeTests` 回归）

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Application tests/SeatFlow.Application.Tests
git commit -m "feat(import): 门面三步导入 + 快照会场取自当前布局"
```

---

### Task 7: 工作台「导入结果」入口与交互

**Files:**
- Create: `src/SeatFlow.Presentation.Avalonia/Services/SeatingResultImportHelper.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/SeatingArrangementViewModel.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/VenueConfigurationViewModel.cs:2038-2048`（`VenueItem` 增 `IsTemporary`）
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/SeatingArrangementView.axaml:86-106`、`:235-293`
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources*.resx`（脚本新增）
- Test: `tests/SeatFlow.Presentation.Tests/SeatingResultImportTests.cs`（新建）

**Interfaces:**
- Consumes: Task 6 的四个门面方法、Task 1 的 DTO、`IFileService.OpenFileBytesAsync`、`IDialogService.ShowMultiOptionAsync`
- Produces:
  - `SeatingResultImportHelper.ImportAsync(byte[] content, string fileName, IApplicationFacade facade, IDialogService dialog, ILogger? logger, CancellationToken ct)` → `Task<SeatingResultCommit?>`
  - `SeatingArrangementViewModel.ImportResultCommand`（`[RelayCommand] ImportResultAsync`）
  - `VenueItem` 记录追加 `bool IsTemporary = false`

- [ ] **Step 1: 写失败测试**

```csharp
[AvaloniaFact]
public async Task 导入结果_临时修改_不写文件并注入临时会场项()
    // dialog.ShowMultiOptionAsync 返回 0；fileService.OpenFileBytesAsync 返回假内容
    // 断言：commit 来自 facade.Received(1).CommitSeatingResultAsync(..., SeatingResultMode.Temporary, ...)
    //       VenueItems 含 IsTemporary==true 且名称以「（临时）」结尾、SelectedVenue 指向它
    //       HasUnsavedChanges == true

[AvaloniaFact]
public async Task 导入结果_非SeatFlow文件_拒绝并提示()
[AvaloniaFact]
public async Task 导入结果_有未保存改动_先走三键拦截()
[AvaloniaFact]
public async Task 导入结果_下拉选择临时会场_不触发LoadVenue()
    // SelectedVenue 换成临时项后：facade.DidNotReceive().LoadVenueAsync(临时Id, ...)
[AvaloniaFact]
public async Task 刷新会场摘要_保留临时项()
    // OnEnterAsync 再次进入 → VenueItems 仍含临时项
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/SeatFlow.Presentation.Tests --filter "FullyQualifiedName~SeatingResultImportTests"`
Expected: 编译失败（`ImportResultCommand` 不存在）

- [ ] **Step 3: 实现**

- i18n：用脚本一次新增（中/英）：
  `Seating_ImportResult`（导入结果/Import result）、`Seating_ImportTitle`、`Seating_ImportOnlySeatFlowFmt`、`Seating_ImportSummaryFmt`、`Seating_ImportOptionTemporary`（临时修改/Temporary）、`Seating_ImportOptionCommit`（导入数据/Import data）、`Seating_ImportSuccessFmt`、`Seating_ImportNotSeatFlow`、`Seating_ImportCorrupted`、`Seating_ImportUnsupportedVersion`、`Seating_ImportStructureChanged`、`Seating_ImportWarningsTitle`、`Seating_ImportIssueUnknownFmt`、`Seating_ImportIssueAmbiguousFmt`、`Seating_ImportIssueDuplicateFmt`、`Seating_ImportVenueConflictFmt`、`Seating_ImportRosterCopiedFmt`、`Seating_ImportTextDiffers`、`Seating_ImportSnapshotDescFmt`、`Seating_ImportTemporarySuffix`（（临时）/(temp)）、`Seating_ImportRosterCopySuffix`（ (导入)/ (imported)）、`Seating_ImportSaveAsNewVenue`（另存为新会场/Save as new venue）、`Seating_ImportCommentHint`（第二行批注文案）、`Seating_ImportNotRosterHint`（拖放提示：座位结果文件，不是名单导入）。
- VM 入口顺序：`IsGenerating` 守卫 → `ShowConfirmAsync`（仅支持 SeatFlow 产物）→ 未保存三键 → `OpenFileBytesAsync` → helper。
- helper：`OpenFileBytesAsync` 由 VM 调用（helper 只编排 parse→三选→prepare→commit→提示），`Parse` 非 `Ok` 时按状态给文案并 `return null`，绝不写文件。
- VM：`ImportResultAsync` 依序执行（`IsGenerating` 直接返回 → 未保存三键拦截 → 选文件 → 解析 → 三选弹窗 → `Prepare` → `Commit` → 状态落地）；新增 `_importedVenueItem`/`_importedDatasetItem` 字段与 `ApplyImportedWorkspace(commit)`；`OnSelectedVenueChanged` 增加 `if (value.IsTemporary) return;`；`OnSelectedVenueChanged`/`OnSelectedDatasetChanged` 在 `IsTemporary` 且 `HasUnsavedChanges` 时先走三键拦截；`RefreshVenueSummariesAsync` 的移除循环跳过 `IsTemporary`（并保持选中）；`TryRestoreWorkspaceAsync` 的 `?? VenueItems.FirstOrDefault()` 改为优先匹配 `_currentLayout.Id`，找不到时保留 `SelectedVenue` 不动；`SaveToSnapshotAsync` 在临时态改调 `_facade.SaveImportedResultAsync()`；`IFileDropHandler.AcceptedFileExtensions` 加 `.xlsx` 并分流（`.seatsets` 走原路径）。
- `BuildExportOptions` 增 `Texts.RecoveryComment = Resources.Seating_ImportCommentHint`（导出侧批注文案随 UI 语言走）。
- XAML：按钮插在 `sf-sep-v`（86 行）与 `SaveSnapshotButton`（89 行）之间，图标 `Icon.ArrowDownload`，`IsEnabled="{Binding !IsGenerating}"`、`Classes.sf-icon="{Binding Layout.IsNarrow}"`、`IsVisible="{Binding !Layout.IsPhone}"`；手机档 `⋯` 菜单在「保存快照」之前加同名项。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/SeatFlow.Presentation.Tests --filter "FullyQualifiedName~SeatingResultImportTests"`，再跑全量 `dotnet test tests/SeatFlow.Presentation.Tests`
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/SeatFlow.Presentation.Avalonia tests/SeatFlow.Presentation.Tests
git commit -m "feat(ui): 工作台新增导入结果入口（临时修改/导入数据/取消）"
```

---

### Task 8: 文档联动与全量验证

**Files:**
- Modify: `docs/INDEX.md`（spec/plan 索引）、`README.md`（功能列表）、`CHANGELOG.md`（Unreleased）
- Modify: `AGENTS.md`（"数据、文件与迁移"或"已知陷阱"补一条：xlsx 恢复载荷与 `Metadata` 表合并、`seatflow` 隐藏表不可删）

**Interfaces:**
- Consumes: Task 1–7 的全部产出
- Produces: 无代码产出

- [ ] **Step 1: 更新文档**

`docs/INDEX.md` 的 specs/plans 列表补两条；`README.md` 功能列表补「从导出的 xlsx 恢复工作区」；`CHANGELOG.md` 的 Unreleased 增一条（含"导出产物新增隐藏恢复表、`Metadata` 表并入"这一**行为变更**）；`AGENTS.md` 补一节 3–5 行的"xlsx 恢复载荷"约定（magic、分块上限、零宽标记、会场不覆盖、快照会场取自内存）。

- [ ] **Step 2: 文档与 i18n 一致性检查**

Run: `python3 scripts/i18n.py check`
Expected: 无缺失/无未使用告警

- [ ] **Step 3: 全量构建与测试**

Run: `dotnet build && dotnet test`
Expected: 0 error；全部测试通过

- [ ] **Step 4: 手工验收（桌面可运行时）**

Run: `dotnet run --project src/SeatFlow.Desktop`
检查：① 生成 → 导出 Excel → 用 Excel 打开，第 2 行有批注、无 `Metadata` 表、`seatflow` 表隐藏；② 关闭应用、删掉该会场与名单后再打开 → 导入该 xlsx → 选「导入数据」→ 工作台恢复座位、会场/名单文件被补写、历史快照多一条；③ 同一文件再导入一次选「临时修改」→ 下拉显示「（临时）」，切换会场被三键拦截。

- [ ] **Step 5: 提交**

```bash
git add docs README.md CHANGELOG.md AGENTS.md
git commit -m "docs: xlsx 恢复功能文档与约定同步"
```
