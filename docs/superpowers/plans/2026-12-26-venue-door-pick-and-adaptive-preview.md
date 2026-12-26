# 会场页门点击放置与自适应预览实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** 把会场页 Grid/Polar 的「门位置」从 X/Y 坐标输入改为与禁用座位同构的预览点击模式（放置/删除/列表命名），并让预览区在宽屏并排、窄屏置底并在进入选择模式时滚到预览。

**Architecture:** 门位置在 Grid/Polar 中存储为 `Obstacle` 的元数据坐标（左上角），预览显示时 Grid 还要乘视觉几何系数、再经 `SeatLayoutSnapshotNormalizer` 平移。因此点击放置需要引入「板面坐标 ↔ 存储坐标」映射（`PreviewPlacementMap`），由预览构建链路产出、VM 在每次重算后保存。门可落在当前板面之外：板面尺寸始终按座位/讲台/门的包围盒归一化，新增超出原范围的门会自动撑大板面。门名通过新增可选字段 `Obstacle.Label` 持久化，门项同时保留 `Obstacle.Id`。视图侧把预览卡片抽成可复用控件，由宿主宽度决定单列/两列；同一 VM 状态驱动两处预览实例（只显示一处）。禁用座位既有 Interaction 保持不变，只增加模式互斥、窄屏滚动与提示文案调整。

**Tech Stack:** .NET 10、Avalonia 12.2.1、CommunityToolkit.Mvvm 8.4、xUnit v3（Core.Tests 4.0.4；Presentation.Tests 锁 3.2.2）、Avalonia.Headless.XUnit（`Avalonia.Skia` 4.159.0）。

**设计依据：** 2026-12-26 与用户的两轮 grilling 访谈结论（见「已确认的设计决定」）；不另建 spec。

> **状态：已实施**（2026-12-26）。实施期与计划的多处偏差：
> - 窄屏进入选择模式的滚动目标改为整张预览卡片（标题、提示与画布）：完整可见时不跳，否则让卡片顶部对齐视口，确保用户能直接点击画布；原计划的「只把标题滚入视口」实测会让画布留在屏外。
> - `VenuePreviewCard` 头部改为两行（第一行标题 + 操作/座位数，第二行模式提示），避免宽屏右列里长提示与按钮重叠；不再保留 `BringHeaderIntoView()`，滚动由主视图按 `EditorScroll` 的视口/内容矩形计算。
> - 新门的默认名序号由单调计数器维护（加载时取「门数」与「已有门名末尾数字最大值」的较大者初始化）；
>   门列表非空时继续递增，删除部分门不重排已有名、也不复用被删号；清空全部门后从「门 1」重新开始。
> - 实施后按用户反馈修订门放置边界：门不再夹回当前内容边界。点击预览画布任意位置（含当前板面外的留白）都以点击点为门中心；门超出原内容范围时，预览板面按包含门的新包围盒自动扩展（四周仍保留 24px 留白），删除外扩门后板面自动收回。
> - 会后按用户反馈增加座位区蒙版限制（导出仅支持布局周边门位）：门模式给座位区（含内部过道）覆盖模糊蒙版，
>   蒙版内禁止新增门、已有门仍可点击删除；门只允许放在会场四周。新增 `DoorPlacementMask` 几何类型与
>   `DoorPlacementMaskTests`，`PreviewState` 同时保存蒙版，预览卡片新增蒙版层。
> - 会后修复 Polar 蒙版越出板面：圆盘改按布局内容（座位/讲台，不含门）的包围矩形裁剪；
>   `DoorPlacementMask` 增加 `ClipBounds`，预览蒙版层按该矩形裁剪，半圆等部分角度布局不再越出板面。

---

## 已确认的设计决定

- **范围**：只改 Grid/Polar 的门位置编辑。Freeform 坐标表、Polar 原点坐标、OOBE、工作台、快照导出、`.csv/.json` 导入导出都不动；Freeform 的门仍走坐标表。
- **宽屏判定**：按会场页编辑区（外壳导航与会场列表之外）的**实际可用宽度**，初始阈值 900px；不按 `LayoutTier.Desktop`（>900 太窄）。阈值实现后可按视觉微调。
- **宽屏布局**：配置列独立滚动；预览固定在右侧，高度尽量占满视口（最小约 380px），窗口过矮时右侧可滚。右列宽度为编辑区宽度的 40%，限制在 380–520px。
- **窄屏布局**：单列一个整页滚动条，预览保持在配置卡片之后、页面下方。
- **窄屏跳转**：仅在窄屏布局**进入**禁用座位/门放置模式时，把预览卡片（标题、提示与画布）滚入视口（顶部对齐，完整可见时不跳）；宽屏不滚；退出模式、点「完成」不滚回。
- **门模式**：门配置卡片的按钮改为「选择门的位置」，进入后变成「完成」；可连续点击放多个门；与禁用座位拾取互斥；预览标题栏在门模式下也有「完成」。禁用座位按钮与「保存禁用选择」保持现状。
- **放置/删除**：门模式下点击空白 = 以点击点为门中心放一个 36×24 门（不吸附、不限制与座位/讲台重叠）；点击已有门框 = 删除，无确认；非门模式点击门不响应。座位区（Grid 为全部座位包围矩形，Polar 为覆盖全部座位的圆盘并裁剪到座位/讲台内容范围，含内部过道）是禁止放置的模糊蒙版区，点击蒙版内不新增，已有门仍可点击删除；点击可落在当前板面外的画布留白，门超出原内容范围时预览板面自动扩展；**本期不做拖动移动**。
- **生效时机**：门放置/删除/改名立即写入编辑器状态并标脏，只有点页面「保存」才落盘；退出模式不回滚。禁用座位继续使用现有草稿 + 「保存禁用选择」流程。
- **模式切换**：进入门模式时自动提交禁用座位草稿并结束后者；进入禁用座位模式时直接退出门模式（门已即时生效）。
- **模式收尾**：保存会场、切换布局类型、切换/新建会场、离开页面时都退出两种模式；禁用座位草稿沿用现有提交/重置逻辑，未保存修改仍走现有三键确认。
- **门名**：门列表每行改为「名称输入框（内联编辑）+ 垃圾桶」，去掉只读「门 N」与 X/Y 输入框。默认名「门 N」，空名/纯空白失焦回退默认名，允许重名；default 名删除后不重排已有名；清空全部门后新门从「门 1」重新开始，否则继续递增。门名持久到 Core 的 `Obstacle.Label`（可空）；旧文件无字段时回退默认名。显示范围只在本页列表与预览门标签，工作台、快照/导出仍显示类型名。
- **禁用座位**：不加列表、不加自定义名字、不新增交互；只改提示文案去「下方」、加互斥与窄屏滚动。
- **保存/文件格式**：`VenueFile` 仍为 1.1，无迁移器；不改变障碍物既有坐标语义，只新增可选字段。

---

## Global Constraints

- 只在 `src/SeatFlow.Presentation.Avalonia`、`src/SeatFlow.Core/Models/Obstacle.cs` 及其测试内改动；不碰 Application/Infrastructure 的生产代码（新字段随既有序列化自动落盘）。
- 颜色/间距/圆角只用现有 `Sf*` 令牌与 `sf-*` 类；不新增硬编码色值；明暗主题同时成立。
- XAML 根元素保留 `x:DataType`（全量编译绑定）；DockPanel 的 Dock 子元素在填充子元素之前；图标用 `FluentIcon`。
- 新增/修改 i18n 只通过 `python3 scripts/i18n.py`（同步三个文件）；不得手改 `.resx`。
- 不新增 NuGet 包；不增加页面、导航入口或菜单项。
- 所有交互/持久化逻辑放在 VM/服务中，视图 code-behind 只做测量、事件转发与滚动；测试用 `AvaloniaFact` 走 headless。
- 现有测试中 `SeatFlow.Presentation.Tests` 不认 `--filter`，用 `--filter-class` / `--filter-method`。
- 注释、提交信息用中文；提交前缀沿用 `feat(venue): ...`。

---

## Review Focus

1. **坐标映射正确性**：Grid 门坐标要经过 `FactorX/FactorY` 与归一化偏移，点击放置、点击命中和保存后的重载必须落在同一位置；Polar 比例为 1 但也要有归一化偏移。放置门不能因内容包围盒扩大而让预览「跳一下」。
2. **点击 vs 拖拽/平移**：门模式下轻点必须被识别为放置/删除；拖动不触发；禁用座位模式与普通模式行为不变；触摸/鼠标都成立。
3. **模式互斥与收尾**：任何入口都不允许两种拾取模式同时为真；保存、切布局、切会场、新建、离开都能清掉模式；禁用草稿的提交语义不丢。
4. **宽窄布局**：编辑区实测宽度决定布局；宽屏左列滚动时预览保持固定；窄屏只有一个滚动条；进入模式滚动到预览后「完成」按钮就在眼前。
5. **兼容与回归**：旧会场无 `Label` 仍可加载、门默认名可读、首次保存后名字稳定；Freeform、OOBE、工作台不受影响；既有禁用座位草稿/清除/保存行为不变。

---

## 任务总览

### Phase 1: 基础能力
- [x] Task 1: `Obstacle.Label` 持久化与测试
- [x] Task 2: `SeatingCanvas` 门拾取点击 API
- [x] Task 3: 预览坐标映射 `PreviewPlacementMap`

### Checkpoint: 基础能力（Tasks 1–3）
- [x] `dotnet build` 通过
- [x] Core 标签测试、Canvas 门点击测试、坐标映射单测全部通过

### Phase 2: ViewModel 行为
- [x] Task 4: 门项 ID / 默认名 / 名称持久化与改名规范化
- [x] Task 5: 门放置模式、模式互斥与收尾、预览映射接入
- [x] Task 6: 点击放置/删除门（映射命中、座位区蒙版与板面自动扩展）
- [x] Task 7: i18n 新增/修改文案

### Checkpoint: ViewModel 行为（Tasks 4–7）
- [x] `VenueDoorNamingTests` / `VenueDoorModeTests` / `VenueDoorPlacementTests` / `DoorPlacementMaskTests` / 既有 `VenueDisabledSeatTests` 全部通过
- [x] `python3 scripts/i18n.py check` 通过

### Phase 3: 界面与响应式布局
- [x] Task 8: 抽取 `VenuePreviewCard` 控件
- [x] Task 9: 门列表命名 UI、门模式按钮与预览提示
- [x] Task 10: 清理废弃坐标文案
- [x] Task 11: 响应式布局状态（VM + 布局计算）
- [x] Task 12: 宽/窄两栏视图与预览卡片复用
- [x] Task 13: 窄屏进入模式滚动到预览

### Checkpoint: 界面（Tasks 8–13）
- [x] 视图编译与 headless 渲染通过（沿用 `VenueDisabledSeatTests` 视图用例）
- [x] 宽/窄布局与跳转完成人工或 headless 截图检查
- [x] `python3 scripts/i18n.py check` 通过

### Phase 4: 文档与收尾
- [x] Task 14: CHANGELOG 与架构/代理文档联动
- [x] 最终验收清单（下）

---

## Task 1: `Obstacle.Label` 持久化与测试

**Description:** 给障碍物加可选名称字段，供门自定义名字持久化。旧文件无该字段必须能加载；非门障碍物不产生无意义的空字段序列化。不升版本、不写迁移器。

**Files:**
- Modify: `src/SeatFlow.Core/Models/Obstacle.cs`
- Add: `tests/SeatFlow.Core.Tests/Models/ObstacleLabelTests.cs`

**Interfaces:**
- Produces: `Obstacle.Label`（`string?`，默认 `null`），序列化键 `label`，`null` 时不写出。

**Steps:**
- [x] **Step 1:** 给 `Obstacle` 加属性与 XML 注释，使用 `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`（需要 `using System.Text.Json.Serialization;`）。不要改 `Id/X/Y/Width/Height/Type` 的既有定义或默认值。
- [x] **Step 2:** 新增测试：带 `Label` 序列化包含 `"label":"后门"`；`Label=null` 时 JSON 不含 `label`；无该字段的旧 JSON 反序列化后 `Label == null`；其余字段往返不变。用 camelCase 序列化选项（与会场文件口径一致）。
- [x] **Step 3:** 运行构建与该测试文件，确认 `VenueFile` 默认版本仍为 `1.1`、没有新增迁移器。

**验收标准:**
- [x] 旧会场 JSON（无 `label`）可直接反序列化，`Label` 为 `null`
- [x] 无名称障碍物不会多出 `label` 键
- [x] 不新增/修改迁移器与文件版本

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Core.Tests --filter "FullyQualifiedName~ObstacleLabel"`

**Dependencies:** 无

**Estimated scope:** S（2 文件）

---

## Task 2: `SeatingCanvas` 门拾取点击 API

**Description:** 自绘画布新增门拾取模式与板面点击事件：轻点任意位置（含座位/已有门区域）只回调板面坐标；不触发座位点击、拖拽或平移。由 VM 决定放置还是删除。禁用座位模式与普通模式保持原行为。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Controls/SeatingCanvas.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/Controls/SeatingCanvas.Gestures.cs`
- Add: `tests/SeatFlow.Presentation.Tests/SeatingCanvasDoorPickTests.cs`

**Interfaces:**
- Produces:
  - `SeatingCanvas.IsDoorPicking`（StyledProperty，`bool`，默认 `false`）
  - `SeatingCanvas.BoardClicked` 事件，参数 `BoardClickEventArgs`：`Point BoardPosition`（板面坐标）
  - `BoardClickEventArgs` 放在 `SeatingCanvas.cs`，与现有 `SeatEventArgs` 并列
- 消费/约束：`IsDoorPicking` 不与 `IsSeatPicking` 同时使用（VM 保证互斥；画布内若同时为真，门模式优先）

**Steps:**
- [x] **Step 1:** 在 `SeatingCanvas.cs` 添加属性（加入 `AffectsRender` 列表）、事件与事件参数；沿用 `SeatLayoutSnapshot` 的板面坐标约定（`ToBoard`，即已包含 Zoom/PanOffset 反算）。
- [x] **Step 2:** 在 `Gestures` 的指针状态机里加门拾取路径：
  - 任意指针（鼠标左键/触摸/笔）按下都不进入平移、座位拖拽、捏合；不改变 `SelectedSeatId`。
  - 抬起位移 ≤ 现有 `DragThreshold`（4px）时触发 `BoardClicked`，位移超过阈值则只清理状态、不触发。
  - 触发门点击时不调用 `SeatClicked` / `SeatDropped`；捕获丢失/取消也清理状态。
  - 保留滚轮缩放（`ToBoard` 会跟随 Zoom/Pan）；不要在门模式下把滚轮事件也换成点击。
- [x] **Step 3:** 添加 headless 测试（可复制 `SeatingCanvasTests` 的 `CreateCanvasWindow` / `ToScreen` 模式）：
  - `IsDoorPicking=true` 时 MouseDown/MouseUp 触发一次 `BoardClicked`，坐标等于按当前 Zoom/Pan 反算的板面坐标；`SeatClicked` 不触发。
  - 拖动超过阈值不触发 `BoardClicked`。
  - 落点在座位矩形上仍走 `BoardClicked`（不触发禁用拾取）。
  - `IsDoorPicking=false` 时既有点击/拖拽/平移行为回归通过。
- [x] **Step 4:** 跑测试并确认既有 `SeatingCanvasTests` 全绿。

**验收标准:**
- [x] 门模式轻点任意板面位置（含座位/空白）都能得到板面坐标
- [x] 门模式拖动不误触放置/删除
- [x] 门模式不触发座位点击、拖拽或平移
- [x] 非门模式无回归

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*SeatingCanvasDoorPickTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*SeatingCanvasTests*"`

**Dependencies:** 无

**Estimated scope:** M（3 文件）

---

## Task 3: 预览坐标映射 `PreviewPlacementMap`

**Description:** 让点击放置能把画布板面坐标映射回 `DoorItem` 存储的元数据坐标。Grid 需要乘 `GridVisualGeometry.FactorX/FactorY` 再叠加归一化平移；Polar 比例为 1、只需叠加平移。产出映射由预览构建链路暴露，不能靠猜 24px 边距。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Services/SeatLayoutSnapshotNormalizer.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/Services/VenueGridPreviewBuilder.cs`
- Add: `src/SeatFlow.Presentation.Avalonia/Services/PreviewPlacementMap.cs`
- Modify/Add tests: `tests/SeatFlow.Presentation.Tests/VenueGridPreviewBuilderTests.cs`（或新 `PreviewPlacementMapTests.cs`）

**Interfaces:**
- Produces:
  ```csharp
  public sealed record PreviewPlacementMap(
      double OffsetX, double OffsetY, double ScaleX, double ScaleY)
  {
      public Point ToBoard(Point stored);   // (x*ScaleX+OffsetX, y*ScaleY+OffsetY)
      public Point ToStored(Point board);   // 逆变换，Scale 必须 > 0
  }
  ```
  - `SeatLayoutSnapshotNormalizer.Normalize(..., out double offsetX, out double offsetY)` 重载：返回现有归一化快照，并给出内容平移量；padding 24 保持为公开常量（门超出原内容后，板面据此保留同样的内容留白）。
  - `VenueGridPreviewBuilder.Build(..., out PreviewPlacementMap placementMap)` 重载：`ScaleX/Y = geometry.FactorX/FactorY`，`OffsetX/Y` 来自归一化。旧 `Build` 重载委托新重载并丢弃映射，OOBE 与既有测试不受影响。
- 约定：归一化后所有内容（座位/讲台/门）的包围盒距板面边缘恒为 `ContentPadding`（24）。门可超出原内容范围，板面尺寸随之自动扩展；VM 点击放置时不把门夹回内容内。

**Steps:**
- [x] **Step 1:** 抽取 `SeatLayoutSnapshotNormalizer` 的偏移结果，新增重载（保留原签名，不要破坏 OOBE/测试调用）。
- [x] **Step 2:** 新建 `PreviewPlacementMap`，实现双向映射与非法 Scale 保护（`ToStored` 在 Scale<=0 时不抛出、由调用方忽略）。
- [x] **Step 3:** 给 `VenueGridPreviewBuilder` 加输出映射的重载；门的额外 overlay 仍按现状 `X*FactorX / Y*FactorY`（宽高保持 36×24，与工作台一致）。
- [x] **Step 4:** 写测试：
  - Grid：对可读座位步进下 `FactorX != 1` 的元数据，`ToBoard` 后门的 overlay 位置与归一化快照一致，`ToStored(ToBoard(p)) ≈ p`。
  - Grid：门 overlay 的板面宽度恒为 36、高度 24（不被 Factor 放大）。
  - 归一化平移：以两个不同布局（座位均非零坐标）验证 `Offset` 不为 0，且 Polar 路径（Scale=1）同样能由偏移反算。
  - 1000 次往返容差（浮点，≤ 1e-6 量级）不失真。
- [x] **Step 5:** 确保旧 `VenueGridPreviewBuilderTests` 与 OOBE 网格预览测试不回归。

**验收标准:**
- [x] 不改变既有 `Build` 签名与 OOBE 行为
- [x] Grid 门坐标与画布显示一致（含视觉放大系数与归一化偏移）
- [x] Polar/通用路径可拿到归一化偏移

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*PreviewPlacementMapTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueGridPreviewBuilderTests*"`

**Dependencies:** 无（由 Task 5、Task 6 消费）

**Estimated scope:** M（4–5 文件）

---

## Task 4: 门项 ID / 默认名 / 名称持久化与改名规范化

**Description:** 让门有稳定 Id 与可持久化名称。加载时旧门无名回退默认名、有 Id 就复用 Id；保存时写回门的 Id 与名称（含默认名），保证删除门后再保存/重载不会重排其余默认名。改名要触发标脏与预览重算；空名在失焦/保存时规范化。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/VenueConfigurationViewModel.cs`（`DoorItem` 也在此文件）
- Add: `tests/SeatFlow.Presentation.Tests/VenueDoorNamingTests.cs`

**Interfaces:**
- Produces:
  - `DoorItem.Id`（`string`，稳定 GUID）、`DoorItem.DefaultLabel`、`DoorItem.EffectiveLabel`（空名回退）
  - `VenueConfigurationViewModel.NormalizeDoorLabel(DoorItem door)`（public；供列表 LostFocus 与保存调用）
  - `DoorItem` 构造函数兼容旧调用形态；所有门都可带 Id 与名称
  - 保存到 `Obstacle`：`Id = door.Id`，`Label = EffectiveLabel`，`Type="Door"`，尺寸与坐标语义不变
- 关键规则：
  - 加载 `RestoreObstaclesFromLayout`：`Label = string.IsNullOrWhiteSpace(obstacle.Label) ? 默认「门 N」 : obstacle.Label`；`DefaultLabel` 按当前顺序生成（用于空名回退和新门编号），`Id` 为空时补 Guid。
  - 新门默认名取当前 `_nextDoorNumber`；加载时按「门数」与「已有门名末尾数字最大值」的较大者 + 1 初始化。门列表非空时继续递增，清空全部门后下一次新增重置为「门 1」；不修改已有门名、不重排已有名。
  - `NormalizeDoorLabel`：trim；空/纯空白回退为 `DefaultLabel`；写回 `Label`。
  - 预览构建使用 `EffectiveLabel`（Grid/Polar 的 `BoardOverlay.Label`）；改名走 `_doorRevision`、脏快照与 120ms 去抖重算。
  - 旧门无 `Label` 在首次保存时写出默认名（这是为「删除重载后默认名不重排」的有意行为，见风险表）。

**Steps:**
- [x] **Step 1:** 扩展 `DoorItem`（Id、DefaultLabel、EffectiveLabel、Label 变更通知）；保留 `X/Y` 用于存储与预览，即使 UI 不再直接编辑。
- [x] **Step 2:** 改 `RestoreObstaclesFromLayout` 与旧的 `AddDoor`（该命令本轮保留以兼容旧 XAML，Task 9 再删）使用新构造与默认名规则。
- [x] **Step 3:** 改 `BuildLayoutDefinition` 的 Grid/Polar 两处门写回逻辑（Id、Label）；Freeform 门此轮不动。
- [x] **Step 4:** 在 `OnDoorItemPropertyChanged` 中加入 `Label`；`NormalizeDoorLabel` 与 `SaveVenue`/`CanLeaveAsync` 前统一规范化；保持 `_doorRevision` 与去抖预览更新。
- [x] **Step 5:** 测试（`VenueDoorNamingTests`，可沿用 `VenueDisabledSeatTests` 的 fake facade 模式）：
  - 加载含两扇门的旧布局（无 Label）：`DoorItems` 默认名 `门 1/门 2`、Id 保留。
  - 保存时用 NSubstitute 捕获 `SaveVenueAsync` 的 `ClassroomLayoutDefinition`：Obstacles 的 `Id`、`Label`、Type、尺寸、坐标正确。
  - 改名后 `DirtyTracker.IsDirty` 为 true、预览门标签随之更新（等待去抖）；清空 + `NormalizeDoorLabel` 回退默认名；纯空白也算空。
  - 删掉一扇门后新增（通过旧 `AddDoor` 或内部构造辅助）：既有门不改名，新门序号不冲突基准正确；清空全部门后新增从「门 1」开始并继续递增。

**验收标准:**
- [x] 旧会场门可加载，默认名可读
- [x] 改门名会标脏并在预览中显示
- [x] 保存写回门 Id/名称，重载后名称保持
- [x] 删门不重排其余门的已有名称

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDoorNamingTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDisabledSeatTests*"`

**Dependencies:** Task 1

**Estimated scope:** M（2 文件）

---

## Task 5: 门放置模式、模式互斥与收尾、预览映射接入

**Description:** 在 VM 中实现 `IsPlacingDoors` 状态机与 `PreviewPickEntered` 事件，并在每次预览重算后保存 `PreviewPlacementMap`。本轮不实现点击命中；门放置/删除的点击逻辑放在 Task 6。模式互斥、禁用草稿提交与各收尾路径必须一次做完整。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/VenueConfigurationViewModel.cs`
- Add: `tests/SeatFlow.Presentation.Tests/VenueDoorModeTests.cs`

**Interfaces:**
- Produces:
  - `IsPlacingDoors`（`[ObservableProperty]`，默认 false）
  - `ShowPreviewDragHint`（`!IsPickingDisabledSeats && !IsPlacingDoors`；两个模式属性变更时都要通知）
  - `ToggleDoorPlacingCommand`（`[RelayCommand] ToggleDoorPlacing`）：未进入时进入（若有禁用座位草稿：提交并结束禁用模式），已进入时退出；无选中会场或 Freeform 布局时 no-op
  - `event EventHandler? PreviewPickEntered`：进入禁用座位模式或门放置模式时各触发一次；退出不触发
  - 预览映射字段在 `RecomputePreviewNow` 中同步生成：Grid 用 Task 3 的 out 参数重载；Polar/Freeform 用归一化 out 偏移构造 `Scale=1` 的映射；未选会场/构建失败清空映射。`BuildPreviewSnapshot` 改为同时产出快照与映射（或等价原子更新），避免半更新。
  - 测试内部读取口（项目已有 `InternalsVisibleTo`）：例如 `internal PreviewPlacementMap? PreviewPlacementMapOrNull => _previewPlacementMap;`
- 行为：
  - 模式互斥与收尾：以下路径一律确保 `IsPlacingDoors = false` 并按现有逻辑提交/重置禁用草稿：`ToggleDisabledSeatsPicking` 进入分支与 `ToggleDoorPlacing` 进入分支；`OnSelectedLayoutTypeChanged`；`SaveVenue`（提交草稿并退出，沿用现有提交时机）；`SelectVenueAsync`/`NewVenue`/`ResetParameters`/`ClearVenueState`/`CanLeaveAsync`。
  - 映射不属于编辑器脏状态：不要放入 `EditorPropertyNames` / `BuildDirtySnapshot`；地图更新不额外触发去抖。
  - 旧的 `AddDoorCommand` 本轮保留（未在 UI 上切换），不要让它破坏新模式状态；Task 9 切 UI 时删除。

**Steps:**
- [x] **Step 1:** 加模式属性/派生属性/事件；引入 `using Avalonia;`（或全限定 `Avalonia.Point`）供后续使用。
- [x] **Step 2:** 让 `RecomputePreviewNow` 在同一个 try 中取得快照与映射（Grid 走 out 参数重载；Polar/Freeform 走归一化 out 偏移；空/失败时两者都清空），并加上内部测试读取口。
- [x] **Step 3:** 在既有禁用座位入口命令、布局切换、保存、选会场、新建、重置、清空、离开路径接入模式互斥/退出与 `PreviewPickEntered`。
- [x] **Step 4:** 测试（`VenueDoorModeTests`）：
  - 进入门模式、再点同一命令退出；无会场/Freeform 时不进入。
  - 禁用座位草稿存在时进入门模式：草稿写入 spec、禁用模式结束、门模式开始；门模式中进入禁用模式：门模式结束、禁用模式开始。
  - `PreviewPickEntered` 只在进入时触发；退出、保存、切布局不触发。
  - 保存/切布局/选会场/新建/离开后 `IsPlacingDoors == false`，禁用草稿语义按既有测试保持。
  - Grid 与 Polar 会场在预览重算后都能通过内部读取口拿到非空映射；未选会场/构建失败后清空。
  - 回归运行既有 `VenueDisabledSeatTests`。

**验收标准:**
- [x] 两模式互相排斥，任何收尾路径不会有残留模式
- [x] `PreviewPickEntered` 语义与模式进入严格对应
- [x] 每次预览重算后映射与快照一致，未选会场/失败时为空
- [x] 模式变化不改变脏快照内容

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDoorModeTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDisabledSeatTests*"`

**Dependencies:** Task 3、Task 4

**Estimated scope:** M（2 文件）

---

## Task 6: 点击放置/删除门（映射命中、座位区蒙版与板面自动扩展）

**Description:** 在 VM 实现 `OnPreviewBoardClicked(Point boardPoint)`：用 `PreviewPlacementMap` 把板面点击换算到门存储坐标；命中已有门就删除；未命中时先检查座位区蒙版，蒙版内不新增，蒙版外以点击点为中心新增。门可超出当前板面，预览构建时由归一化按包含门的包围盒自动扩展板面。门集合增删后同步重建预览与映射，保证下一次点击不读到旧映射；改名仍保持现有去抖。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/VenueConfigurationViewModel.cs`
- Add: `src/SeatFlow.Presentation.Avalonia/Services/DoorPlacementMask.cs`
- Add: `tests/SeatFlow.Presentation.Tests/VenueDoorPlacementTests.cs`
- Add: `tests/SeatFlow.Presentation.Tests/DoorPlacementMaskTests.cs`

**Interfaces:**
- Consumes: Task 5 的 `_previewPlacementMap` / `IsPlacingDoors`、Task 4 的 `DoorItem` 名称/Id 字段、Task 3 的映射。
- Produces: `OnPreviewBoardClicked(Point boardPoint)`（public，供 View 转发 `BoardClicked`）。
- 行为：
  - 守卫：仅 `IsPlacingDoors && SelectedLayoutType is Grid or Polar && _previewPlacementMap is not null` 时处理；否则 no-op。
  - 命中门：将每个 `DoorItem` 左上角用 `map.ToBoard` 换算到板面，加上固定 36×24 矩形，从后往前（顶层优先）检测；命中则移除并立即重建预览/映射。
  - 座位区蒙版：Grid 取全部座位的包围矩形；Polar 取以映射后的极坐标原点为圆心、覆盖全部座位四角的圆盘，并以座位/讲台（非门覆盖物）内容包围盒作为 `ClipBounds` 裁剪，保证半圆等部分角度布局不越出板面。预览构建时与快照/映射一起存入 `PreviewState`，`PreviewDoorMask`/`IsDoorMaskVisible` 暴露给视图；蒙版只禁止新增，不阻止点击已有门删除。
  - 新增门：不夹取，直接用点击点作为门中心；`storedCenter = map.ToStored(boardPoint)`；`DoorItem.X = storedCenter.X - 18/ScaleX`、`Y = storedCenter.Y - 12/ScaleY`（Grid 的门宽高不被 Factor 放大，所以除以 Scale）。门超出原内容时，`SeatLayoutSnapshotNormalizer` 会按包含门的包围盒重算板面尺寸并保留 `ContentPadding` 留白。使用 `DoorItem` 的默认名与稳定 Id。
  - 门集合增/删（点击或列表垃圾桶）后**同步**重建预览与映射（跳过 120ms 去抖）；改名仍走去抖。`_suppressEditorTracking` 期间不误触发；保留 `_doorRevision` 与脏快照。

**Steps:**
- [x] **Step 1:** 实现 `OnPreviewBoardClicked`（读取映射、命中删除、蒙版校验、按点击点新增）；注意映射为 null、Scale<=0 时的安全退回。
- [x] **Step 2:** 调整门集合变更处理，使增/删同步重算预览与映射，不改变既有参数编辑/改名的去抖路径。
- [x] **Step 3:** 测试（`VenueDoorPlacementTests`）：
  - Grid 会场：在预览内容内某板面点点击 → 新增一扇门、映射落点正确（用内部映射把 `DoorItem` 反算回板面验证）、门集合修订/脏状态更新；再点击同一门 → 删除。
  - 在门中心附近 36×24 内点击可删除；点击蒙版外空白新增；点击当前板面外的画布留白也按点击点新增且板面自动扩展；删除外扩门后板面收回。
  - Polar 会场同样能放置/删除（Scale=1 + 偏移）。
  - 座位区中间/两排过道/圆盘圆心点击不新增；蒙版内已有门仍可点击删除；`DoorPlacementMaskTests` 覆盖矩形/圆盘几何、内容裁剪与空布局；视图测试覆盖半圆 Polar 布局的蒙版裁剪不越出板面。
  - 非门模式/Freeform 时 `OnPreviewBoardClicked` no-op；门模式中走列表垃圾桶删除后立刻再点击仍命中正确映射。
  - 改名不触发同步重算（或至少映射不因改名而变化），预览门标签按 Task 4 更新。

**验收标准:**
- [x] 门可连续点击放置、可点击已有门删除、可垃圾桶删除
- [x] 放置位置与画布显示一致（Grid/Polar）
- [x] 点击/列表删门后映射立即正确
- [x] 门编辑即时标脏，退出模式不改变门数据

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDoorPlacementTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*DoorPlacementMaskTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDisabledSeatTests*"`

**Dependencies:** Task 2、Task 4、Task 5

**Estimated scope:** M（4 文件）

---

## Task 7: i18n 新增/修改文案

**Description:** 为门放置入口、完成按钮、模式提示与新禁用座位提示准备中英文同步文案。本轮只新增/修改；废弃的坐标 tooltip 在 Task 10 删除（避免在 XAML 仍引用时破坏编译）。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources.resx`
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources.en-US.resx`
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources.Designer.cs`（仅由脚本生成）

**Interfaces:**
- Adds: `Common_Done`（完成 / Done）、`Venue_DoorPickHint`（门仅能放置在会场的四周；点击留白放门，点击已有门删除 / Doors can only be placed around the venue; click the clear area to place, or a door to remove.）
- Modifies:
  - `Venue_AddDoor` → 选择门的位置 / Choose door location
  - `Venue_AddDoorTooltip` → 点击后在预览中放置门 / Click to place doors in the preview
  - `Venue_DisabledSeatsPickHint` → 在预览中点选座位 / Pick seats in the preview（去掉「下方 / below」）

**Steps:**
- [x] **Step 1:** 运行脚本（示例，按实际键名与措辞微调）：
  ```bash
  python3 scripts/i18n.py modify Venue_AddDoor --zh "选择门的位置" --en "Choose door location"
  python3 scripts/i18n.py modify Venue_AddDoorTooltip --zh "点击后在预览中放置门" --en "Click to place doors in the preview"
  python3 scripts/i18n.py modify Venue_DisabledSeatsPickHint --zh "在预览中点选座位" --en "Pick seats in the preview"
  python3 scripts/i18n.py add Common_Done --zh "完成" --en "Done"
  python3 scripts/i18n.py add Venue_DoorPickHint --zh "门仅能放置在会场的四周；点击留白放门，点击已有门删除" --en "Doors can only be placed around the venue; click the clear area to place, or a door to remove."
  ```
- [x] **Step 2:** 运行 `python3 scripts/i18n.py check`，确认三文件同步且 Designer 属性存在。
- [x] **Step 3:** 不要在本任务删除 `Venue_DoorXTooltip` / `Venue_DoorYTooltip`（Task 9 移除引用、Task 10 删除）。

**验收标准:**
- [x] 新增键在 zh/en 资源文件与 Designer 中都存在
- [x] 修改后的文案在 en-US 下完整、无「下方/below」

**验证:**
- [x] `python3 scripts/i18n.py check`

**Dependencies:** 无（Task 9 消费）

**Estimated scope:** S（3 文件，脚本生成）

---

## Task 8: 抽取 `VenuePreviewCard` 控件

**Description:** 把当前预览卡片（标题、提示、保存按钮、座位数、`SeatingCanvas`）抽成独立 `UserControl`，为后续「宽屏右列 + 窄屏内联」两处实例复用做准备；本轮不改变任何可见行为。

**Files:**
- Add: `src/SeatFlow.Presentation.Avalonia/Views/VenuePreviewCard.axaml`
- Add: `src/SeatFlow.Presentation.Avalonia/Views/VenuePreviewCard.axaml.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml.cs`

**Interfaces:**
- Produces: `VenuePreviewCard`（`x:DataType="vm:VenueConfigurationViewModel"`）：
  - StyledProperty `CanvasHeight`（`double`，默认 `380`），绑定内部画布容器 `Height`
  - 坐标点击处理从主视图 code-behind 迁移到卡片 code-behind：`OnPreviewSeatClicked`
- 消费：`SeatingCanvas` 的 `Snapshot`、`SeatClicked`（以及 Task 9 加的 `IsDoorPicking` / `BoardClicked`）

**Steps:**
- [x] **Step 1:** 新建 `VenuePreviewCard.axaml`，把 `VenueConfigurationView.axaml` 中现有预览 `Border`（标题、提示、保存按钮、`PreviewSeatCountDisplay`、`SeatingCanvas`、`Border Height=380`）完整搬入；根元素用 `x:DataType`。
- [x] **Step 2:** 在 code-behind 定义 `CanvasHeightProperty`（默认 380），内部 `Height` 绑定到它；搬入 `OnPreviewSeatClicked` 并调用 `vm.OnPreviewSeatClicked(e.Seat)`（保持现有行为）。
- [x] **Step 3:** 在主视图中用 `<views:VenuePreviewCard x:Name="PreviewCard" />` 替换原预览卡片（此时只出现一处），添加 `xmlns:views`；删除主视图 code-behind 的 `OnPreviewSeatClicked`。
- [x] **Step 4:** 确认布局/样式不回归（卡片 `sf-card`、内嵌 `sf-inset`、间距不变），跑 headless 视图测试。

**验收标准:**
- [x] 预览顶部/底部、按钮与提示行为不变
- [x] 主视图不再包含预览实现细节
- [x] 既有禁用座位视图测试与回归通过

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDisabledSeatTests*"`

**Dependencies:** 无（Task 9/12 依赖）

**Estimated scope:** M（4 文件）

---

## Task 9: 门列表命名 UI、门模式按钮与预览提示

**Description:** 把门配置列表改成「名称输入框 + 垃圾桶」，新增「选择门的位置 / 完成」入口与门模式提示，并把预览 `SeatingCanvas` 接到门点击事件上。此任务同时切换 UI 到新命令并删除旧的 `AddDoorCommand`。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenuePreviewCard.axaml`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenuePreviewCard.axaml.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/VenueConfigurationViewModel.cs`（删除旧 `AddDoorCommand`）

**Interfaces:**
- Consumes: Task 4 的 `NormalizeDoorLabel`、Task 5/6 的 `IsPlacingDoors` / `ToggleDoorPlacingCommand` / `ShowPreviewDragHint` / `OnPreviewBoardClicked`、Task 7 的文案、Task 8 的卡片控件。
- Produces:
  - 门列表项：`TextBox`（`Text="{Binding Label, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"`，`LostFocus` 调 VM 规范化）+ 垃圾桶（既有 `RemoveDoorCommand`）；删除只读 `Label` 与 X/Y `NumericUpDown`。
  - 门卡片头部：普通态按钮「选择门的位置」`IsVisible="{Binding !IsPlacingDoors}"`；放置态主按钮「完成」`IsVisible="{Binding IsPlacingDoors}"`；两者同一 `ToggleDoorPlacingCommand`。
  - 预览卡片：`SeatingCanvas` 增加 `IsDoorPicking="{Binding IsPlacingDoors}"` 与 `BoardClicked` 处理；标题栏门模式显示「完成」按钮（同命令），禁用了 `Venue_DragHint` 在有任一模式时隐藏（用 `ShowPreviewDragHint`）、门模式显示 `Venue_DoorPickHint`、禁用模式显示既有 `Venue_DisabledSeatsPickingHint`。门模式下在画布上层显示座位区 `DoorMask`（`SfDoorMaskBrush` + `BlurEffect`，命中测试关闭），位置由 `PreviewDoorMask` 经 `SeatingCanvas.BoardRectToCanvas` 在缩放/平移/快照/尺寸变化时更新；Polar 用圆角裁成圆盘，并按 `ClipBounds` 对蒙版层裁剪。

**Steps:**
- [x] **Step 1:** 改门配置卡片的 `ItemsControl` 行模板：名称 `TextBox` + 垃圾桶；保留 `Border` 分隔与行距；移除 X/Y 与只读文案。名称失焦/回车后调用 `NormalizeDoorLabel`（失焦用 code-behind，回车可复用同一 handler 或键盘事件）。
- [x] **Step 2:** 把门卡片入口按钮改为普通/进行中两态；更新 tooltip 使用 Task 7 文案。保留旧 `AddDoorCommand` 直到本步骤改完 XAML 后，再从 VM 删除 `AddDoor`。
- [x] **Step 3:** 在 `VenuePreviewCard` 接 Canvas 门属性/事件，code-behind 新增 `OnPreviewBoardClicked` → `vm.OnPreviewBoardClicked(e.BoardPosition)`；加门模式「完成」按钮与三条提示的显隐绑定（添加 VM 的 `ShowPreviewDragHint` 通知或已有等价属性）。
- [x] **Step 3b:** 在 `VenuePreviewCard` 加 `DoorMask` 模糊蒙版层：订阅 VM 的 `PreviewDoorMask`/`IsDoorMaskVisible` 与画布 `Zoom`/`PanOffset`/`Snapshot`/尺寸变化，调用 `BoardRectToCanvas` 更新蒙版位置与 Polar `ClipBounds` 裁剪；DataContext 切换/卸载时退订旧 VM。
- [x] **Step 4:** 确认当前列表布局不用坐标输入；`Venue_DoorXTooltip/Y` 在本任务后已无 XAML 引用。
- [x] **Step 5:** 验证：编译；进入门模式后窗口 headless 截图非空；运行禁用座位视图用例（模式切换按钮仍可用）。

**验收标准:**
- [x] 门列表只含名称输入框与垃圾桶
- [x] 门卡片按钮按模式切换「选择门的位置 / 完成」，预览标题栏门模式出现「完成」
- [x] 点击预览触发 VM 门点击；提示文案按模式切换
- [x] 门模式显示座位区模糊蒙版；蒙版内点击不新增、已有门可删除；退出模式隐藏蒙版；窄屏跳转与宽屏布局不回归
- [x] 旧 `AddDoorCommand` 无残留引用

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDisabledSeatTests*"`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDoorPlacementTests*"`

**Dependencies:** Task 4、Task 5、Task 6、Task 7、Task 8

**Estimated scope:** M（5 文件）

---

## Task 10: 清理废弃坐标文案

**Description:** 在门列表移除 X/Y 输入后，删掉不再有引用的坐标 tooltip 文案键，保持 `i18n.py check` 干净。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources.resx`
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources.en-US.resx`
- Modify: `src/SeatFlow.Presentation.Avalonia/Lang/Resources.Designer.cs`

**Interfaces:**
- Removes: `Venue_DoorXTooltip`、`Venue_DoorYTooltip`（先确认全仓无引用）

**Steps:**
- [x] **Step 1:** `grep -rn "Venue_DoorXTooltip\|Venue_DoorYTooltip" src tests` 确认仅在资源/Designer 中。
- [x] **Step 2:** `python3 scripts/i18n.py delete Venue_DoorXTooltip` 与 `... delete Venue_DoorYTooltip`。
- [x] **Step 3:** `python3 scripts/i18n.py check` 并重新构建。

**验收标准:**
- [x] 删除的两个键不再出现
- [x] 三资源文件同步，构建通过

**验证:**
- [x] `python3 scripts/i18n.py check`
- [x] `dotnet build`

**Dependencies:** Task 9

**Estimated scope:** S（3 文件）

---

## Task 11: 响应式布局状态（VM + 布局计算）

**Description:** 把宽窄判定、右列宽度与预览画布高度做成可测试的纯计算 + VM 状态，由视图在尺寸变化时喂入编辑区实际宽高。

**Files:**
- Add: `src/SeatFlow.Presentation.Avalonia/Services/VenuePreviewLayout.cs`（或同等布局计算类）
- Modify: `src/SeatFlow.Presentation.Avalonia/ViewModels/VenueConfigurationViewModel.cs`
- Add: `tests/SeatFlow.Presentation.Tests/VenuePreviewLayoutTests.cs`

**Interfaces:**
- Produces（示例签名，常量可按视觉微调但集中在计算类）:
  ```csharp
  public static class VenuePreviewLayout
  {
      public const double SideBySideMinWidth = 900;
      public const double PreviewColumnMinWidth = 380;
      public const double PreviewColumnMaxWidth = 520;
      public const double PreviewColumnWidthRatio = 0.4;
      public const double PreviewMinCanvasHeight = 380;
      public const double PreviewChromeHeight = 96; // 标题/内边距预留，按视觉检查微调

      public static bool IsSideBySide(double editorWidth);
      public static double ColumnWidth(double editorWidth);
      public static double CanvasHeight(double editorHeight, bool sideBySide);
  }
  ```
  - VM：
    - `IsPreviewSideBySide`、`PreviewColumnWidth`、`PreviewCanvasHeight`（只读通知属性，默认 false / 380 / 380）
    - `UpdateEditorViewport(double width, double height)`：非正尺寸忽略；宽 >= 900 进入并排；宽度 = clamp(0.4*width, 380, 520)；宽屏画布高度 = max(380, height - ChromeHeight)，窄屏固定 380；仅变化时通知。不得计入脏快照。

**Steps:**
- [x] **Step 1:** 新建布局计算类与常量。
- [x] **Step 2:** 在 VM 加状态、更新方法与属性通知，确保这些属性不出现在 `EditorPropertyNames` / `BuildDirtySnapshot`，`UpdateEditorViewport` 不标脏、不触发预览重算。
- [x] **Step 3:** 测试：
  - 899/900/901 宽度边界：`IsSideBySide` 为 false/true/true（900 为含边界的最小并排宽度）。
  - 宽度 900、1200、1600 时列宽分别为 380、480、520（按 0.4 与 clamp）。
  - 高度低于/高于下限时画布高度为 380 / 视口减去 chrome。
  - 传入 0/负数不修改现有状态；重复相同尺寸不触发多余 PropertyChanged（可选）。

**验收标准:**
- [x] 视觉参数集中在纯计算类，VM 不持有点击/布局 UI 细节
- [x] 布局状态变化不使会场变脏

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenuePreviewLayoutTests*"`

**Dependencies:** 无

**Estimated scope:** S/M（3 文件）

---

## Task 12: 宽/窄两栏视图与预览卡片复用

**Description:** 在会场页把编辑器重排为「配置列 + 预览列」的响应式结构：宽屏预览固定在右列（不随配置列滚动），窄屏预览回到配置卡片之后、同一滚动流内。由视图测量编辑区实际宽高并调用 `UpdateEditorViewport`。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml.cs`
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenuePreviewCard.axaml`（如需要，让 `CanvasHeight` 绑定生效）

**Interfaces:**
- Consumes: Task 11 的 VM 属性、Task 8 的 `VenuePreviewCard`、Task 9 的完整预览内容。
- Produces（结构示例）:
  ```xml
  <!-- 编辑器区域（保留空态覆盖） -->
  <Grid x:Name="EditorRegion" SizeChanged="OnEditorRegionSizeChanged">
    ...空态...
    <Grid IsVisible="{Binding HasSelectedVenue}" ColumnDefinitions="*,Auto">
      <ScrollViewer x:Name="EditorScroll" Grid.Column="0">
        <StackPanel ...>
          <!-- 原有所有配置卡片（唯一一份） -->
          <views:VenuePreviewCard x:Name="InlinePreviewCard"
                                  IsVisible="{Binding !IsPreviewSideBySide}"
                                  CanvasHeight="380" />
        </StackPanel>
      </ScrollViewer>
      <ScrollViewer x:Name="SidePreviewScroll" Grid.Column="1"
                    Width="{Binding PreviewColumnWidth}"
                    IsVisible="{Binding IsPreviewSideBySide}"
                    VerticalScrollBarVisibility="Auto">
        <views:VenuePreviewCard x:Name="SidePreviewCard"
                                CanvasHeight="{Binding PreviewCanvasHeight}" />
      </ScrollViewer>
    </Grid>
  </Grid>
  ```
- 两个预览实例共用同一 VM DataContext、同一 `PreviewSnapshot`；同一时刻只可见一个。

**Steps:**
- [x] **Step 1:** 在 `VenueConfigurationView.axaml.cs` 的 `EditorRegion.SizeChanged` 里用当前 `Bounds.Width/Height` 调 `vm.UpdateEditorViewport(...)`；并在 `Loaded`、`DataContextChanged` / `AttachedToVisualTree` 时补一次（避免首次尺寸未触发导致窄屏闪烁）。`EditorRegion` 应包住编辑器列（与空态同一区域），不包含会场列表与全局导航。
- [x] **Step 2:** 重排 XAML：把预览卡片从配置 StackPanel 中移到新的两列结构；窄屏内联在配置后，宽屏固定在右列；宽屏右列宽度/可见性绑定 VM；保留空态、列表抽屉/遮罩、工具栏/状态栏不动。确认 `DockPanel` 顺序与既有样式类不变。
- [x] **Step 3:** 宽屏下右侧预览列不参与左侧滚动；若高度不足以放下最小预览，右侧自身可滚（`SidePreviewScroll`）；窄屏仅保留 `EditorScroll` 一个主滚动。确认两处预览不会同时在视觉树中可见。
- [x] **Step 4:** 用 headless 视图测试或截图/手动检查：
  - 编辑区宽 ≥900：两个 `VenuePreviewCard` 中只有右侧可见、左侧配置独立滚动后预览仍在视口；
  - 编辑区宽 <900：只有内联预览可见、位于配置后；窄屏/宽屏切换时模式与列表状态保持。
  - 可选：在视图测试中用 `FindControl<VenuePreviewCard>("SidePreviewCard")` / `InlinePreviewCard` 断言可见性，如果 headless 窗口宽度能稳定触发尺寸事件。

**验收标准:**
- [x] 宽屏预览位于配置右侧且不随配置滚动
- [x] 窄屏预览位于配置下方且全页只有一个主滚动
- [x] 空态、列表抽屉、禁用座位/门模式不受影响

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDisabledSeatTests*"`
- [x] 手动/截图：至少一个宽屏、一个窄屏（或 headless 等价验证）

**Dependencies:** Task 8、Task 9、Task 11

**Estimated scope:** M（3 文件）

---

## Task 13: 窄屏进入模式滚动到预览

**Description:** 视图监听 VM 的 `PreviewPickEntered`：窄屏布局下，在进入禁用座位或门放置模式时把内联预览卡片标题滚入视口；宽屏、退出模式、保存、切换布局都不滚动；已在视口内不跳。

**Files:**
- Modify: `src/SeatFlow.Presentation.Avalonia/Views/VenueConfigurationView.axaml.cs`
- （可选测试）Add/Modify: `tests/SeatFlow.Presentation.Tests/VenuePreviewLayoutTests.cs` 或新视图测试

**Interfaces:**
- Consumes: Task 5 的 `PreviewPickEntered`、Task 11 的 `IsPreviewSideBySide`、Task 12 的 `InlinePreviewCard` / `EditorScroll`；滚动目标由整张内联预览卡片计算（不再依赖卡片自身方法）。

**Steps:**
- [x] **Step 1:** 在视图生命周期中正确订阅/退订当前 DataContext 的 `PreviewPickEntered`（处理 `DataContextChanged`、重复订阅、VM 缓存复用）；事件处理时若 `IsPreviewSideBySide` 为 true 或 `InlinePreviewCard` 不可见则忽略。
- [x] **Step 2:** 窄屏时用 `Dispatcher.UIThread.Post(...)`（等待本次绑定/布局完成）计算 `InlinePreviewCard` 相对 `EditorScroll` 的顶部位置：整张卡片完整可见时不滚；否则把卡片顶部对齐视口（`EditorScroll.Offset` 夹在 `[0, Extent.Height - Viewport.Height]`），保证标题、提示与画布都可点。
- [x] **Step 3:** 只在进入模式事件发生时滚动；不使用 `IsPickingDisabledSeats` / `IsPlacingDoors` 属性变化直接触发，避免初始化、退出、切换时误滚。
- [x] **Step 4:** 验证：
  - 窄屏从配置顶部点「选择门的位置」或「添加禁用座位」→ 预览卡片进入视口且画布完整可见；
  - 点击预览中的「完成」→ 不滚回顶部；
  - 宽屏进入模式 → 不改变滚动位置；
  - 预览已在视口内 → 不跳动（手动或 headless 检查）；
  - 订阅在离开/切换 DataContext 后不会重复触发。

**验收标准:**
- [x] 仅窄屏进入两种模式时把预览卡片（含画布）滚入视口；完整可见时不跳
- [x] 宽屏与所有退出路径无滚动
- [x] 无重复订阅/事件泄漏

**验证:**
- [x] `dotnet build`
- [x] `dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*VenueDoorPlacementTests*"`
- [x] 手动检查窄屏跳转（以及 headless 可用时的截图）

**Dependencies:** Task 5、Task 8、Task 11、Task 12

**Estimated scope:** S（1 文件 + 可选测试）

---

## Task 14: CHANGELOG 与架构/代理文档联动

**Description:** 按仓库文档联动规则记录本次行为与数据结构变化。

**Files:**
- Modify: `CHANGELOG.md`
- Modify: `ARCHITECTURE.md`
- Modify: `AGENTS.md`

**Steps:**
- [x] **Step 1:** `CHANGELOG.md` 在 `[Unreleased]` 下加条目：
  - Added/Changed：Grid/Polar 门改为预览点击放置/删除、可命名并持久化、门模式与禁用座位互斥、门模式座位区蒙版与四周限制、宽屏右侧预览/窄屏下方预览与跳转、旧门默认名回退。
  - 注明：门名存 `Obstacle.Label`（可选、无迁移）、默认名删除后不重排；清空全部门后新门从「门 1」重来；旧门首次保存会写入默认名（`venueHash` 因此变化是预期）。
- [x] **Step 2:** `ARCHITECTURE.md` 在障碍物/布局模型处补充 `Obstacle.Label` 可选字段与门名用途（不要改其他章节口径）。
- [x] **Step 3:** `AGENTS.md` 在「会场」/「JSON 约定」相关段落补一行：门在会场页按点击模式编辑，名称存 `Obstacle.Label`（空回退「门 N」），宽屏预览并排、窄屏置底（如文档已有对应段落才加；保持简短）。
- [x] **Step 4:** 检查文档里没有把 `LayoutTier.Desktop` 写成宽屏判定（必须是编辑区实际宽度），以及没有承诺禁用座位新增列表/名字。

**验收标准:**
- [x] CHANGELOG 条目与实现一致
- [x] 数据模型文档记录可选 Label 与兼容策略
- [x] AGENTS 不产生与实现矛盾的旧说法

**验证:**
- [x] `git diff -- docs CHANGELOG.md ARCHITECTURE.md AGENTS.md` 人工检查

**Dependencies:** Tasks 1–13 完成后

**Estimated scope:** S（3 文件）

---

## 最终验收清单（人工 / headless）

- [x] **Grid 门**：点「选择门的位置」进入 → 门模式显示座位区模糊蒙版；四周点击放门（落点=门中心，板面外可自动扩展）→ 点击已放置门删除 → 列表垃圾桶删除；不拖动、不吸附。
- [x] **Polar 门**：同样操作与位置映射正确；切换 Grid/Polar 时模式退出，门数据沿用既有语义。
- [x] **座位区蒙版**：Grid 为座位包围矩形、Polar 为覆盖全部座位的圆盘并按座位/讲台内容裁剪；蒙版内点击不新增，已有门仍可点击删除；退出模式隐藏蒙版。
- [x] **自由点**：Freeform 坐标表、导入导出、类型下拉与预览都不变；没有门配置卡片。
- [x] **门名**：内联改名即时显示在预览门标签；清空失焦回退默认名；保存后重新进入/重启名称保留；默认名删除不重排，清空全部门后新门从「门 1」开始。
- [x] **模式互斥**：禁用座位有草稿时进入门模式 → 草稿提交并结束；在门模式点禁用座位入口 → 结束门模式进入禁用模式。
- [x] **收尾**：保存、切换布局、切换/新建会场、离开页面后模式清空；离开时未保存修改仍走现有三键确认。
- [x] **宽屏**：编辑区宽 ≥900 → 预览在配置右侧固定，配置列独立滚动；进入模式不滚。
- [x] **窄屏**：预览在配置下方；进入禁用座位/门模式自动滚到预览卡片（画布完整可见）；完整可见时不跳；退出/完成不滚回。
- [x] **禁用座位回归**：草稿、反选、保存、清除全部、切布局自动应用、视图渲染测试全绿；提示文案不再说「下方」。
- [x] **数据兼容**：旧 `.venue.json` 无 `label` 可加载；保存后门 Id/名称写回；无 `label:null` 的非门噪声；无迁移器/版本变化。
- [x] **i18n/主题**：中英文都无截断；只有 `sf-*` 类与令牌，未见硬编码颜色；宽屏/手机预览均正常。

**验证命令（收尾）：**
- [x] `dotnet build`
- [x] `dotnet test`（全量）
- [x] `python3 scripts/i18n.py check`
- [x] `git diff` 审阅所有改动；确认未改 Application/Infrastructure 生产代码

---

## Risks and Mitigations

| 风险 | 影响 | 缓解 |
|---|---|---|
| Grid 的视觉放大系数与归一化偏移反算错误 | 点击放下的门与鼠标位置不一致或保存后偏移 | Task 3 的 Board↔Stored 单测 + Task 6 用内部映射回算测试；实现时先验证 `FactorX != 1` 的 Grid |
| 门放在内容边界外导致包围盒扩大/画布重排 | 连续点击时门位置跳、映射过期 | 这是预期行为：归一化按包含门的包围盒自动扩展板面并保留 `ContentPadding` 留白；增删门后同步重建预览与映射；改名只走去抖；测试覆盖板面外点击与删除收回 |
| 门列表删除门导致映射过期 | 下一次点击放错位置 | 门集合增删同步 `RecomputePreviewNow`（不走 120ms 去抖）；仅在改名时去抖 |
| 门模式蒙版拦截画布点击、位置偏离或 Polar 蒙版越出板面 | 门无法放置/误放、视觉错误 | 蒙版层 `IsHitTestVisible=false`；位置通过 `SeatingCanvas.BoardRectToCanvas` 订阅 `Zoom/PanOffset/Snapshot` 与尺寸变化；Polar 圆盘用 `ClipBounds` 裁剪并在视图层设置裁剪几何；视图测试校验位置、裁剪与蒙版内点击 |
| 两种拾取模式状态打架 | 点击座位触发禁用 vs 放门、按钮文案错乱 | VM 单一互斥入口；Canvas 内门模式优先；Task 5 状态机测试覆盖全部切换/收尾路径 |
| 布局重构影响既有预览/禁用座位测试 | 视图测试或 UI 回归 | Task 8 先纯抽取不改行为；每个 UI 任务后跑 `VenueDisabledSeatTests`；宽/窄两处预览只有一个可见 |
| 两个预览实例各自 auto-fit 或重复绑定事件 | 隐藏实例持资源/潜在误触发 | 只在一个实例可见时交互；事件在 `VenuePreviewCard` 内按 VM 转发；隐藏实例只绑定快照、不接收输入 |
| 旧文件首次保存写入默认门名导致 `venueHash` 变化 | 旧快照可能提示布局变更 | 这是名称落盘的预期结果；非门障碍物用 `WhenWritingNull` 不写空字段；CHANGELOG 说明；快照提示按现有完整性逻辑接受 |
| 中间任务删除旧命令/旧资源导致 XAML 编译断 | 构建失败、难以二分 | `AddDoorCommand` 保留到 Task 9 UI 切换后再删；`Venue_DoorXTooltip/Y` 在 Task 9 移引用、Task 10 才删键 |
| `BringIntoView` 在已可见时仍跳动或未对齐顶部 | 窄屏体验差 | 任务内手动检查；必要时按 `EditorScroll` 视口与卡片矩形先判可见再定位卡片顶部 |
| 触摸在门模式下与平移/捏合冲突 | 手机无法放置 | Task 2 在门模式禁用平移/拖拽/捏合，轻点才触发；`SeatingCanvasDoorPickTests` 覆盖触摸/鼠标；手动手机宽度检查 |

---

## Open Questions

无。设计决定已由两轮 grilling 锁定；仅剩视觉调参（阈值附近的一两像素、预览 chrome 高度预留、右列宽度比例）在 Task 11/12 的实现与手动检查中微调，且需保持本计划中的上下限与决策不变。
