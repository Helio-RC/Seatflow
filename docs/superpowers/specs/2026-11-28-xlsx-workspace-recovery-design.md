# 从工作台 xlsx 产物恢复重建工作区 设计

- 日期：2026-11-28
- 状态：已确认（Q1–Q20 访谈通过 + builder check 处置完毕，路线 A），待用户审阅
- 目标分支：`main`
- 范围：工作台（排座工作台）导出产物 ↔ 导入恢复；不改 `.seatsets` 数据包通道

## 1. 背景与问题

### 1.1 起因

教师把排座结果导出成 xlsx 带走（打印/存档/发给同事），之后需要回到 SeatFlow 继续工作：
换台机器、重装、或只想把某一次排座结果重新调出来微调。目前唯一的完整恢复手段是
`.seatsets` 数据包，而它不在"工作台导出"这个入口里——用户手上最可能持有的产物是 xlsx。

本功能：**导入工作台导出的 xlsx，重建工作区（内存）与快照，并按需补写会场/名单文件**。

### 1.2 现状事实（改前）

| 事实 | 位置 | 影响 |
|---|---|---|
| 导出的 xlsx 只有**姓名文本**，没有 `SeatId`/`StudentId` | `ExcelSeatingExporter.BuildLayoutWorkbook` | 姓名 → ID 的映射在导出时即丢失 |
| 学生名由 `studentNames[sid]` 填入 `ExportCell.Text` | `ApplicationFacade.ExportSeatingPlanAsync` | ID 无法从产物反推 |
| `Metadata` 工作表仅 4 项（导出时间/布局名/视角/副标题），无 venueId/datasetId | `ExcelSeatingExporter.BuildMetadataSheet` | 无法定位会场与名单 |
| 打印网格是布局的**派生视图**（过道列/讲台行/`EmptyPositions`/`ColumnRowCounts`/间距/门坐标全部压平成文本） | `LayoutSeatingExportModel.FromLayout` | 会场**无法**从表格反推 |
| Freeform 布局导出被直接拒绝 | `SeatingArrangementViewModel.ExportAsync` | 本功能天然不覆盖 Freeform |
| 快照需要 `seatId → studentId` + `studentNames` + `venueHash` + 嵌入 `venueFile` | `ApplicationFacade.CreateSnapshotAsync` | 只靠姓名写不出可回滚的快照 |
| 已有 `.seatsets` 全量打包/恢复通道（含类别复选弹窗） | `SeatSetsService` / `SeatSetsImportHelper` / `SeatSetsSelectionWindow` | 本功能必须与其划清边界 |
| 会场/名单文件带内容哈希 | `VenueFile.ContentHash` / `RosterFile.StudentsHash` | 可直接用于"内容是否一致"判定 |
| 未分配列表 = `_workspace.Students` − 已分配 | `SeatingArrangementViewModel.UpdateRightPanelAsync` | "把人放进未分配"= 不给他分配，无需额外代码 |
| `IDialogService.ShowMultiOptionAsync` 返回 `null/0/1/2` | `IDialogService` | 三按钮弹窗无需新造壳 |

### 1.3 相关约定（AGENTS.md）

- Grid 座位按行主序生成；会场编辑保存时按 `(Row, Column)` 复用座位 ID（保快照 `SeatAssignments` 不失效）。
- 快照创建时把完整布局嵌入 `Metadata["venueLayout"]`（预览自包含）；`venueHash` 用于完整性黄/红提示。
- 新文件格式版本写在 `file_versions.json`；**本功能不新增应用数据文件类型**，xlsx 载荷自带 `payloadVersion`。
- 长任务用 `SafeExecuteAsync(Func<CancellationToken,Task>, TimeSpan, title)`，超时远小于 Watchdog 45s。

## 2. 目标与非目标

### 目标

1. 工作台导出的 **Excel（学生视角/教师视角均可）**产物自包含重建所需数据，且仍然是一份可直接打印的座位表。
2. 「导入结果」按钮（命令栏「保存」左侧 + 手机档 `⋯` 菜单 + 工作台 `.xlsx` 拖放）→ 三选弹窗 → 重建工作区。
3. **临时修改**：仅重建内存，不写任何文件；**导入数据**：重建内存 + 落盘快照（承载"要重建数据的话写入快照"）。
4. 会场/名单**按需补写**：缺失才写；哈希一致跳过；内容不同时**会场绝不覆盖**、名单写副本。
5. 表格文本即为准：用户在 Excel 里改名/换人后再导入，工作台反映表格状态。

### 非目标

- 不做"无载荷 xlsx"的姓名回填（本次改动前的产物一律拒绝，要求重新导出）。
- 不做 Freeform 恢复；不恢复应用设置/策略配置（仍走 `.seatsets`）。
- 不做"表格结构被修改后仍尽力对齐"（插入行/删除列/改 sheet 名 → 拒绝）。
- 不把 xlsx 变成 `.seatsets` 的替代备份格式。

## 3. 路线与取舍

| 路线 | 做法 | 取舍 | 结论 |
|---|---|---|---|
| **A（选定）** | 表格优先：载荷提供结构与名单，**格子文本决定人员座位** | 支持在 Excel 里改名/换人；代价是文本是弱类型，重名/错字需降级告警 | ✅ |
| B | 载荷优先：按 `expectedAssignments` 恢复，表格只做校验 | 结果绝对确定，但用户在 Excel 里的修改一律作废 | ❌ 与目标 5 冲突 |
| C | 纯表格文本，不嵌数据 | 产物干净，但会场无法还原、姓名重名即失败、快照写不出 | ❌ |
| D | 把 `.seatsets` chunk 原样塞进 xlsx | 复用导入器，但两套格式同时演进，且 `.seatsets` 按路径还原文件、不认内存态 | ❌ |

## 4. 载荷设计

### 4.1 存放形态

- 新增**隐藏工作表** `seatflow`（`ws.Hidden = eWorkSheetHidden.Hidden`），`Seating` 表结构不变（第 1 行标题、第 2 行副标题、第 3 行留空、第 4 行起数据）。
- 隐藏表布局：
  - `A1` = magic `SEATFLOW-RECOVERY-1`
  - `A2` = 载荷 JSON 的 SHA256（hex）
  - `A3..An` = `base64(gzip(payloadJson))` 分块，每块 ≤ 30000 字符（避开 Excel 单元格 32767 上限）
- **原 `Metadata` 工作表合并进载荷**（不再单独存在）：`exportedAt` / `layoutName` / `perspective` / 会场名 / 名单名 / 座位数全部在 payload 里；人可读信息由第 2 行副标题承担。
- 纯 plan 导出路径（`layout == null`）同样处理，两条路径行为一致；`ExportOptions.IncludeMetadata` 语义变为"是否写入隐藏恢复表"。
- Excel 的"文档检查器"会清掉批注与隐藏内容——此时 magic 缺失，走"不是 SeatFlow 产物"拒绝分支（见 §7.1），文案提示重新导出。

### 4.2 payload schema（v1.0）

```jsonc
{
  "payloadVersion": "1.0",
  "appVersion": "2.1.0+abc1234",
  "exportedAt": "2026-11-28T14:03:11+08:00",
  "perspective": "StudentView",           // StudentView | TeacherView
  "venue": {
    "id": "a1b2c3d4",
    "name": "三号阶梯教室",
    "contentHash": "<sha256>",
    "file": { /* VenueFile JSON —— 由内存中的 _currentLayout 序列化，见 §5 */ }
  },
  "roster": {
    "id": "0f9e8d7c",
    "name": "2026级计算机1班",
    "studentsHash": "<sha256>",
    "file": { /* RosterFile JSON —— 由 _currentWorkspace.Students 序列化，含 Student.Id/身高/性别 */ }
  },
  "grid": {                                // 视觉网格 → 座位映射（不靠重新推算）
    "layoutType": "Grid",
    "rowCount": 6,
    "colCount": 10,
    "cells": [
      { "r": 1, "c": 3, "kind": "podium" },
      { "r": 2, "c": 1, "kind": "aisle" },
      { "r": 2, "c": 2, "kind": "seat", "seatId": "s-..." },
      { "r": 2, "c": 5, "kind": "blank" }
    ]
  },
  "expectedAssignments": { "seatId": "studentId" },   // 导出时的基线，用于差异提示
  "marks": ["studentIdA", "studentIdB"],             // 仅"名单内重名"的学生
  "texts": { "unassigned": "未分配", "podium": "讲台", "door": "门" }
}
```

- `grid.cells` 的 `kind` ∈ `seat | aisle | podium | blank`；只有 `seat` 参与人员回填。
- `texts.unassigned` 用于区分"空座（文本 = 未分配 / Unassigned / 空）"与"人名叫未分配"。
- 名单原文来自 `_currentWorkspace.Students`，因此重建后 `Student.Id` 与导出时一致——快照、`StrategyDatasetConfig` 里的成员引用才不会断。
- **载荷一律取自内存**（`_currentLayout` + `_currentWorkspace.Students`），**不读磁盘原文**。原因：从历史快照回滚后 `_currentLayout` 是快照嵌入的布局、磁盘同 ID 会场可能已被改过或删除；"临时导入 → 再导出"时磁盘上根本没有对应会场/名单。读磁盘会导出"网格来自 A 版布局、载荷是 B 版布局"的文件，导入端按 `grid.cells[].seatId` 在载荷布局里找座位时会静默丢分配。
- 哈希口径：把 `JsonVenueRepository.SaveAsync`（序列化两次算 `ContentHash`）与 `JsonStudentDatasetRepository.SaveAsync`（Id 排序算 `StudentsHash`）里的算法抽成共用静态方法，导出端与仓储端用**同一实现**，保证"构造出的哈希"与"落盘后的哈希"可比。

### 4.3 重名消歧：单元格零宽标记

- 只有当**名单内存在同名者**时，才给对应座位格文本追加不可见标记；其余格子完全靠 `grid` 映射。
- 约定：`U+2063` 起始 + 定长 12 位二进制（`U+200B`=0，`U+2060`=1，值为 `marks` 数组下标）+ `U+2063` 结束。
- 读取时先剥离 `[\u200B\u2060\u2063]` 再比姓名；写入任何持久化文本前也必须剥离（不允许把不可见字符写进快照/名单）。
- 只影响复制粘贴（会带走不可见字符），不影响显示宽度与打印。

### 4.4 第 2 行信息行批注

在副标题行合并区左上格（`Seating!A2`）加批注（`ExcelRange.AddComment(text, "SeatFlow")`）：

> 推荐在 SeatFlow 中微调完成后重新导出；若要在表格内调整座位，请**剪切单元格**而不是删除重打文字——直接改文字可能导致该座位表无法被重新导入Seatflow。

理由：本功能的失败模式绝大多数来自"手工重打姓名/删字"，批注是唯一能在导出后仍留在用户眼前的提醒。

## 5. 导出侧改动

1. `ExportCell` 增加 `SeatId` / `StudentId`（可空）；`LayoutSeatingExportModel.FromLayout` 在 Grid/Polar/Freeform 三条分支填充（`assignments` 与 `seat.Id` 都在手边，无新增查询）。
2. 新增 Core 模型 `SeatingRecoveryPayload`（§4.2），挂在 `ExportOptions.Recovery`（`SeatingRecoveryPayload?`，默认 null）。
3. `ApplicationFacade.ExportSeatingPlanAsync` / `ExportSeatingPlanBytesAsync` 构建载荷：由 `_currentLayout` 序列化 `VenueFile`（`Version` 取当前文件版本、`VenueId = layout.Id`，用共用哈希算法算 `contentHash`）+ 由 `_currentWorkspace.Students` 序列化 `RosterFile`（`Description = 数据集名`、按 Id 排序算 `studentsHash`）。**不读仓储原文**，也不因"取不到"而静默降级——布局路径下这两份内存数据必然存在。
4. `ExcelSeatingExporter.BuildLayoutWorkbook`：写隐藏表 + 零宽标记 + A2 批注；删除独立 `Metadata` 工作表；PDF/CSV/PNG 三个导出器**不读**载荷字段（行为不变）。
5. 纯 plan 导出路径（`layout == null`）**保持现状**：仍写它自己的 `Metadata` 表，不写载荷——该路径没有视觉网格、无法回填，产物本来就不可恢复（公共 API 保留，工作台不走它）。
6. 全流程仍是纯函数式构建（`BuildLayoutWorkbook` 同步），WASM 与桌面共用同一份实现。

## 6. 导入侧设计

### 6.1 解析（Infrastructure）

新增 `XlsxSeatingResultReader`（`ISeatingResultReader`）：输入字节流，输出 `SeatingResultParse`：

| 结果 | 判定 |
|---|---|
| `NotSeatFlow` | 无 `seatflow` 表 / magic 不匹配 |
| `Corrupted` | base64 解码 / gzip 解压 / JSON 反序列化 / SHA256 比对失败 |
| `UnsupportedVersion` | `payloadVersion` 主版本 > 支持版本 |
| `StructureChanged` | `Seating` 表数据行数/sheet 名/网格规模与 `grid` 不符 |
| `Ok` | 以上皆过 |

解析只读文件，不触碰仓储——**预演与提交共用同一次解析结果**。

### 6.2 回填（Application）

`IApplicationFacade` 新增三步：

```csharp
Task<SeatingResultParse> ParseSeatingResultAsync(byte[] content, CancellationToken ct = default);
Task<SeatingResultPlan> PrepareSeatingResultAsync(SeatingResultParse parse, CancellationToken ct = default);
Task<SeatingResultCommit> CommitSeatingResultAsync(SeatingResultPlan plan, SeatingResultMode mode, CancellationToken ct = default);
```

`PrepareSeatingResultAsync` 计算"将要发生什么"，不写任何文件：

- 按 `grid` 把每个座位格还原成 `(seatId, 文本)`，剥零宽标记；
- 文本 → 学生：与名单姓名精确匹配（去首尾空白；匹配前剥离不可见字符）；
- 判定四类异常：`UnknownText`（名字不在名单）、`AmbiguousName`（名单内重名且无可用标记）、`DuplicateSeat`（同一学生占两座）、`EmptySeat`（文本为空或等于 `texts.unassigned`）；
- 产出 `assignments`（可确定的部分）+ `warnings` + 会场/名单的**落盘计划**（写/跳过/冲突/副本）。

`CommitSeatingResultAsync(plan, mode)`：

- `Temporary`：只设 `_currentWorkspace` / `_currentLayout` / `_currentDatasetId`（新 ID），不落任何文件；
- `Import`：按落盘计划写文件（见 §6.3）→ 写一条快照 → 复用同一套工作区状态；
- 两种模式都返回 `SeatingResultCommit`（实际写入的文件、快照 ID、告警摘要、临时项信息供 UI 注入下拉）。

### 6.3 落盘规则

| 对象 | 不存在 | 哈希一致 | 内容不同 |
|---|---|---|---|
| 会场 | 写入（走 `SaveAsync`，`VenueId` 沿用） | 跳过 | **不写**；画布用载荷会场；快照记**载荷**哈希并告警 |
| 名单 | 写入（走 `SaveAsync`，ID 沿用） | 跳过 | 写**副本**：新 ID + 名称后缀「(导入)」 |
| 快照 | — | — | 两种模式差异：`Import` 必写；`Temporary` 不写 |

- **保真口径 = 语义级（Q19）**：写盘一律走现有 `SaveAsync`（`RosterFile.Metadata.importedAt` 会被重写为当前时间、`Version` 取当前文件版本、`StudentsHash` 重算；`VenueFile.ContentHash` 重算）。写完后按共用哈希算法**回读比对**：与载荷哈希相等 → 视为"数据未改变"；不等 → 告警"本机数据与导出时不一致"，不计入成功项。文件字节不保证相同（时间戳/缩进/版本号），不做 raw 读写接口。
- 快照的 `venueFile`/`venueHash` **统一从 `_currentLayout` 序列化生成**（不再走 `_venueRepo.GetRawVenueFileAsync`）。这样"临时态点保存""离开拦截里的保存""`RollbackToSnapshotAsync` 内部的自动备份快照"三条入口自动都正确——后者由门面内部调用、VM 插不上手，若继续从仓储取会场，会写出一条丢嵌入会场的不可逆快照。布局未被修改时该哈希与文件哈希相同。
- 快照 `Metadata.importedFrom` = { 文件名, `exportedAt`, 载荷 SHA256, 来源会场名, 来源名单名 }，描述文案走 i18n。
- `Temporary` 模式后点「保存」：先按上表补写会场/名单，再写快照；**会场冲突时弹两选**「另存为新会场 / 取消」（不提供"写一个不含会场的快照"这条降级路径）。

### 6.4 差异提示

用 `expectedAssignments` + 导出视角重渲染后的期望文本与单元格文本比对，只用于**提示**（"表格内容与导出时不同，已按表格恢复"），不改变恢复结果。

## 7. 边界与拒绝清单

1. 非 xlsx / 打不开 / 无 `seatflow` 表 → 「这不是 SeatFlow 工作台导出的座位结果文件」。
2. 载荷损坏（base64/gzip/JSON/hash） → 「文件已损坏，请重新导出」。
3. `payloadVersion` 主版本过高 → 「请先升级 SeatFlow」。
4. 结构被改（行/列数、sheet 名） → 「表格结构已被修改，请重新导出后导入」。
5. Freeform 载荷 → 「自由布局暂不支持恢复」。
6. 当前有未保存改动 → 先走三键拦截：「保存当前并存为快照后导入 / 放弃当前改动并导入 / 取消」。
7. 正在生成（`IsGenerating`）→ 按钮禁用。
8. 空表（0 个座位格）→ 允许导入（还原空会场 + 名单）。

## 8. UI 与交互

- **按钮**：`SeatingArrangementView.axaml` 中插在 `sf-sep-v`（第 86 行）与 `SaveSnapshotButton`（第 89 行）之间；沿用 `sf-btn` / `Classes.sf-icon` 随 `Layout.IsNarrow` 图标化、`CommandTextVisible` 控制文字、`IsVisible="{Binding !Layout.IsPhone}"`；手机档在 `⋯` 菜单补一项（导出项之前）。
- **入口提示**：按下「导入结果」**先**弹确认框（`ShowConfirmAsync`）——「仅支持导入由 SeatFlow 工作台导出的座位结果文件（.xlsx）」，用户确认后才打开文件选择框；拖放 `.xlsx` 不走这一步（文件已经选好）。
- **三选弹窗**（复用 `ShowMultiOptionAsync`，消息正文含 3–4 行摘要：会场 / 名单 / 座位数 / 导出时间）：

  > 会场：三号阶梯教室　名单：2026级计算机1班　座位：48　导出时间：2026-11-28 14:03
  >
  > 「临时修改」只在本次会话中还原，不写入任何文件；「导入数据」会把会场/名单（如需）与一条快照落盘。

  按钮：`临时修改`（0）/ `导入数据`（1）/ `取消`（2）。
- **结果提示**：成功后状态栏 + 告警弹窗（若有 `UnknownText`/`AmbiguousName`/`DuplicateSeat` 或会场冲突）。
- **下拉框**：复用会场则选中原项；名单副本选中副本项；`Temporary` 模式在 `VenueItems`/`DatasetItems` 注入临时项（名称后缀「（临时）」）并选中，离开页面即消失；`_isRestoringWorkspace` 同款门控防止注入过程触发 reload 覆盖。
- **临时态下动下拉框（Q20）**：切换会场/名单前走三键拦截——「保存并存为快照后切换 / 放弃临时结果并切换 / 取消」，与既有"切换数据集"三键语义一致。同时修两处隐患：① `RefreshVenueSummariesAsync`/`RefreshDatasetItemsAsync` 重建集合时必须保留当前选中的临时项（不能因磁盘上不存在而被移除）；② `TryRestoreWorkspaceAsync` 里 `?? VenueItems.FirstOrDefault()` 的兜底不得抢走临时项。
- **拖放**：`IFileDropHandler.AcceptedFileExtensions` 增补 `.xlsx`，与按钮共用同一 helper（提示文案里写明"座位结果文件，不是名单导入"）。
- **Web**：走 `IFileService.OpenFileBytesAsync`（桌面/浏览器同一条路径），不依赖临时文件。

## 9. 改动点清单

| 层 | 文件 | 改动 |
|---|---|---|
| Core | `Models/LayoutSeatingExportModel.cs` | `ExportCell` 增 `SeatId`/`StudentId` 并在三条构建分支填充 |
| Core | `Models/SeatingRecoveryPayload.cs`（新） | 载荷模型 + `GridCellInfo` |
| Core | `Models/ExportOptions.cs` | 增 `SeatingRecoveryPayload? Recovery` |
| Core | `Models/SeatingResult*.cs`（新） | `SeatingResultParse`/`Plan`/`Commit`/`Mode`/`Issue` |
| Core | `Interfaces/ISeatingResultReader.cs`（新） | 解析契约 |
| Infrastructure | `Exporters/ExcelSeatingExporter.cs` | 隐藏表、合并元数据、零宽标记、A2 批注 |
| Infrastructure | `Readers/XlsxSeatingResultReader.cs`（新） | 解析 + 校验 |
| Infrastructure | `Utils/ContentHashHelper.cs` + 两个仓储 | 抽出会场/名单哈希共用算法，供导出端与落盘端共用（行为不变，仅去重） |
| Application | `Interfaces/IApplicationFacade.cs` | 三步 API + `SaveImportedResultAsync`（临时模式下的保存） |
| Application | `Services/ApplicationFacade.cs` | 载荷构建、Prepare/Commit、`CreateSnapshotAsync` 的 venueFile/hash 改从 `_currentLayout` 序列化 |
| Application | `Services/ServiceCollectionExtensions.cs` | 注册 `ISeatingResultReader` |
| Presentation | `ViewModels/SeatingArrangementViewModel.cs` | `ImportResultCommand`、三键拦截（含临时态切换会场/名单）、三选弹窗、结果提示、临时项注入与刷新保值、保存分支、拖放 |
| Presentation | `Views/SeatingArrangementView.axaml` | 按钮 + 手机档菜单项 |
| Presentation | `Services/SeatingResultImportHelper.cs`（新） | 选文件→解析→弹窗→准备→提交→提示（桌面/Web/拖放共用） |
| Presentation | `Lang/Resources*.resx`（3 个） | 新增 key（用 `scripts/i18n.py add`） |
| Docs | `docs/INDEX.md`、`README.md`、`CHANGELOG.md`、本文件 | 联动更新 |

## 10. 测试与验收

**Infrastructure**
- 导出：隐藏表存在且 magic/hash 正确；**不存在** `Metadata` 工作表；`A2` 有批注；重名格带零宽标记、非重名格不带。
- 往返：`导出 → Parse → Prepare`，`seatId→studentId` 全等；名单学生逐条相等（含 `Id`）且 `studentsHash` 相等；会场座位/障碍物/元数据逐条相等且 `contentHash` 相等（**语义级，非字节级**）。
- 可见文本生效：改名后 Prepare 得到改后的对应学生。
- 重名无标记 → `AmbiguousName`，相关学生未分配。
- 结构篡改（删一行 / 改 sheet 名）→ `StructureChanged`。
- 普通人员 xlsx（无 magic）→ `NotSeatFlow`。
- 分块截断 → `Corrupted`，不抛未处理异常。

**Application**
- 会场缺失→写入；写入后回读哈希相等→计为成功；内容不同→不写 + 快照记载荷哈希。
- 名单内容不同→副本（新 ID + 后缀）；副本写入后 `studentsHash` 与载荷相等。
- 回读哈希不等（例如本机迁移把老会场重写）→ 告警且不计入成功项。
- `Temporary` 不写任何文件；`SaveImportedResultAsync` 补写后写快照；会场冲突返回"需另存新会场"。
- 临时态（会场不在磁盘）调用 `CreateSnapshotAsync` → 快照仍带嵌入 `venueFile`（来自 `_currentLayout`），回滚可用。

**Presentation（Headless）**
- 点击按钮 → 三选弹窗 → `Temporary` 后 `HasUnsavedChanges = true` 且下拉含「（临时）」项。
- 有未保存改动时导入 → 走三键拦截。
- 临时态下切换会场/名单 → 走三键拦截；`RefreshVenueSummariesAsync` 后临时项仍在且保持选中。
- 拖入 `.xlsx` 与点击按钮走同一 helper。

## 11. 风险与回滚

| 风险 | 处置 |
|---|---|
| Excel"文档检查器"清理隐藏内容/批注 | magic 缺失 → 明确拒绝并提示重新导出 |
| 用户在表格里重打姓名（断字/错字） | `UnknownText` 告警 + 座位留空；A2 批注在导出时就提醒"请剪切单元格" |
| 载荷体积（>1000 人名单） | gzip 后约数十 KB，分块 2–3 格；`ExportTimeout` 仍为 30s，实测纳入验收 |
| 会场冲突被静默降级 | 一律弹窗/告警，不写不含会场的快照 |
| `CreateSnapshotAsync` 改为从内存布局生成 `venueFile`/`venueHash` | 与既有快照同口径（同一序列化与哈希算法）；历史快照不受影响；用"回滚后完整性检查"用例回归 |
| 保存/切换入口分散（保存按钮、离开拦截、回滚前自动备份） | 统一在门面层解决（快照数据源改为内存），不靠 VM 分叉 |
| 回滚 | 纯新增入口；导出侧字段增补为可空，旧导出器/其它格式不受影响；`.seatsets` 通道不动 |

## 12. 决策记录（访谈 Q1–Q20）

| # | 决策 |
|---|---|
| Q1 | 载荷自包含且完整（会场原文 + 名单原文含 ID/身高/性别 + 座位映射） |
| Q2 | 仅工作台现场恢复；设置/策略配置仍归 `.seatsets` |
| Q3 | 无载荷的旧 xlsx 直接拒绝，不做姓名回填 |
| Q4 | 会场永不覆盖；名单哈希不同写副本 |
| Q5/Q6 | 三按钮弹窗：临时修改（仅内存）/ 导入数据（落盘快照）/ 取消 |
| Q7 | 隐藏表 + gzip/base64 分块；`Metadata` 工作表合并进载荷 |
| Q8 | 恒定嵌入，不设隐私开关 |
| Q9 | 临时模式可点保存：先补写会场/名单再写快照 |
| Q10 | 会场冲突照写快照，`venueHash` 用载荷哈希并告警 |
| Q11 | 以表格可见文本为准；重名用单元格隐写消歧；无法分辨则告警 + 未分配 |
| Q12 | 支持把 `.xlsx` 拖到工作台 |
| Q13 | 仅重名单元格写零宽后缀（最小剂量隐写） |
| Q14 | 未知姓名/重名/一人两座：座位留空 + 完成后汇总告警，不中断导入 |
| Q15 | 表格结构改动 → 拒绝导入 |
| Q16 | 保存时会场冲突 → 另存为新会场 / 取消（两选） |
| Q17 | 导入后下拉指向实际生效对象；临时模式注入「（临时）」项 |
| Q18 | 有未保存改动时先走三键拦截 |
| Q19 | 保真口径 = **语义级**：写盘走现有 `SaveAsync`，写入后回读比对哈希；不做 raw 读写接口、不保证文件字节相同 |
| Q20 | 临时态下切换会场/名单 → 三键拦截（保存并存为快照后切换 / 放弃并切换 / 取消）；临时项须在 `Refresh*` 后存活 |
| 追加 | 第 2 行信息行加批注：建议在 SeatFlow 内微调后再导出；改座位请剪切单元格而非删除重打 |

## 13. 设计评审（builder check）处置

由一名未参与访谈的工程师按"能否据此制定实施计划"评审，提 5 条，处置如下：

| # | 问题 | 处置 |
|---|---|---|
| 1 | 载荷里的会场/名单取自磁盘原文还是内存？ | **取内存**（§4.2/§5）：磁盘原文在"快照回滚后""临时导入后"与画面不一致，会导出网格与载荷错版的文件 → 静默丢分配 |
| 2 | "原文逐字节还原"现有仓储做不到（名单 `importedAt` 重写、`StudentsHash` 重算；会场只有 raw 读没有 raw 写） | **改语义级**（Q19）：写入后回读哈希比对；§10 断言同步改写 |
| 3 | 临时态的保存散落在三个入口（保存按钮、离开拦截、`RollbackToSnapshotAsync` 内部自动备份） | **统一在门面层**：`CreateSnapshotAsync` 的 `venueFile`/`venueHash` 改从 `_currentLayout` 生成，三条入口自动正确 |
| 4 | 临时态下切换会场/名单会被现有代码拆掉（`OnSelectedVenueChanged`、`Refresh*`、`FirstOrDefault` 兜底） | **Q20**：三键拦截 + 刷新保值 + 兜底让位（§8） |
| 5 | 纯 plan 导出路径没有视觉网格，与 §6.1 结构校验矛盾 | **该路径不写载荷**（§5.5），保持现状，产物不可恢复 |

## 14. 留给实现者的自留地

- 载荷字段名/常量、隐藏表名（暂定 `seatflow`）、`marks` 位编码细节；
- 副本命名格式（`{原名} (导入)`）与临时项后缀（`（临时）`）；
- i18n key 命名（建议 `Seating_Import*` 前缀，统一用 `scripts/i18n.py add`）；
- 三步 API 的 DTO 具体形状、`SeatingResultIssue` 的枚举划分；
- 测试用夹具（在 `tests/SeatFlow.Infrastructure.Tests/Exporters/` 建一个可复用的导出夹具）。
