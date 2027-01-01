# AGENTS.md

本文件是本仓库 AI 编码代理的唯一主指南。
文档地图与「改代码需联动哪些文档」见 `docs/INDEX.md`；架构细节见 `ARCHITECTURE.md`。

## 语言约定

- 对话、思考、代码注释一律使用中文。

## 环境与构建

- 执行 GUI 操作前先确认无头环境（检查 `DISPLAY` / `WAYLAND_DISPLAY`）与 .NET 10 SDK；avdt（Avalonia DevTools）仅桌面可用。

```bash
dotnet build                                   # 构建全部项目（SeatFlow.slnx，需 .NET 10 SDK）
dotnet test                                    # 全部测试（xUnit v3 + Microsoft.Testing.Platform）
dotnet test --project <测试工程> --filter "FullyQualifiedName~Xxx"  # 筛选测试（见下，仅 xunit.v3 4.x 工程）
dotnet test --project tests/SeatFlow.Presentation.Tests --filter-class "*XxxTests*"  # Presentation.Tests 专用写法
dotnet run --project src/SeatFlow.Desktop      # 启动桌面应用
```

**筛选语法按工程分两种**（`global.json` 的 `test.runner = Microsoft.Testing.Platform`，SDK 10 原生 MTP 模式，
不要加 `--` 分隔符）：`Core/Application/Infrastructure.Tests`（xunit.v3 4.0.4）用
`--filter "FullyQualifiedName~Xxx"`；`SeatFlow.Presentation.Tests`（锁定 xunit.v3 3.2.2）**不认 `--filter`**，
用 `--filter-class "*XxxTests*"` / `--filter-method "*用例名*"`。裸 `dotnet test` 不带 `--project` 会跑全量。

**测试栈**：4 个项目 —— `*.Core.Tests` / `*.Application.Tests` / `*.Infrastructure.Tests`（xunit.v3 4.0.4）
+ `SeatFlow.Presentation.Tests`（Headless UI，**锁定 xunit.v3 3.2.2**，4.0.x 会 `MissingMethodException`；
用 `Avalonia.Skia` 真实绘制，**`SkiaSharp.NativeAssets.Linux` 与托管 `SkiaSharp` 必须同版本（4.159.0）**，版本错配时 `SkiaSharpVersion.CheckNativeLibraryCompatible` 会在 Linux 上崩溃）。
其余项目 `<ImplicitUsings>enable</ImplicitUsings>`，项目级 using 在 `Usings.cs`（Application.Tests 为 `Using.cs`）。
**没有** `Directory.Build.props` / `Directory.Packages.props` —— 包版本直接写在各自 `.csproj`。
根 `dotnet-tools.json` 只含本地工具 `avdt`（Avalonia DevTools）与 `vpk`（Velopack CLI），首次使用前 `dotnet tool restore`。

## 架构

- **技术栈**：.NET 10 + Avalonia **12.2.2** + CommunityToolkit.Mvvm 8.4 + **ReactiveUI.Avalonia 12.1.9**
  双范式共存：视图层保持普通 `UserControl`；新 VM 可用 `ReactiveObject`/`[Reactive]`/`ReactiveCommand`/`WhenAnyValue`，
  存量 VM 仍以 CTK 源生成器为主。决策见 `docs/adr/ADR-014`。解决方案文件为 `SeatFlow.slnx`（XML 格式）。
- **分层（自底向上）**：
  - **Core** — 领域实体、策略接口与 12 个内置实现、领域服务、`SeatingWorkspace`、数据提供者接口。
  - **Infrastructure** — CSV/XLSX/JSON 读写（EPPlus 8）、导出器（Excel/CSV/PDF/图片）、三种布局构建器、仓储、迁移系统。
  - **Application** — `IApplicationFacade`（UI 唯一入口）、`StrategyExecutionPipeline`、撤销/重做命令、DI 注册。
  - **Presentation.Avalonia** — 共享 UI 类库（`net10.0;net10.0-browser`）。
  - 依赖链：`Presentation.Avalonia` → `Application` → `Core`；`Infrastructure` → `Core`。
- **日志**：Serilog 4 + `ILogger<T>`，文件 sink，`AppSettings.CategoryOverrides` 支持分模块等级；详见 `docs/LOGGING.md`。
- **双壳**：`SeatFlow.Desktop`（EXE，AssemblyName=`SeatFlow`）与 `SeatFlow.Browser`（WASM 静态站）。
  存储经 `ILocalDataStore`（桌面=文件系统 / WASM=IndexedDB）；PDF/图片导出、自动更新、Watchdog、单实例仅桌面；
  Web 对话框为 overlay；文件拖放两端均可用（WASM 先把浏览器文件写入 MEMFS 临时路径），关闭/刷新未保存提示在 Web 走 `beforeunload`。桌面主窗最小 360×480（可缩至手机比例，与浏览器共用同一响应式三档布局）。浏览器外壳 `MainView : UserControl`（不能构造 `Window`），JSON 需反射序列化开关，
  CJK 由嵌入 Noto Sans SC 回退，语言在 `Program.Main` 于 Avalonia 启动前异步预加载。
  启动加载页以 `wwwroot/index.html` 的 `.avalonia-splash` 为契约（运行时按类名添加 `splash-close` 隐藏，类名与样式不可删改），进度经 `withModuleConfig({ onDownloadResourceProgress })` 上报。
  **WASM 运行时语言切换**需 `UseSystemResourceKeys=false` + `main.js` 的 `loadAllSatelliteResources: true`（详见 `docs/WebDeployment.md`）。
  **PWA**：`wwwroot/manifest.webmanifest` + 根作用域 `wwwroot/sw.js`（入口 network-first、带 10 位指纹的 `_framework` 资源 cache-first、导航断网回退缓存的根键 `'./'`；`SHELL_ASSETS` 的启动页条目只保留 `'./'`（其余入口脚本/图标仍保留），`_headers`/`404.html`/`robots.txt` 不进入 SW 入口列表）。Cloudflare Pages 会把 `/index.html` 308 重定向到 `/`，SW 只在响应未重定向（`redirected === false`）且导航路径为作用域根（根部署为 `/`、子路径部署为 `/sub/`）时写入根键缓存，避免离线回退拿到 308 响应或其它 HTML 路由；`_headers` 把 `_framework/*.dat` 声明为 `application/wasm` 以触发 Cloudflare 自动压缩（否则 `application/octet-stream` 不在压缩白名单）。顶层 `404.html` 关闭 Pages 的 SPA 回退（缺失路径/资源 404，回链 `/`）。**首次访问后能离线启动靠两步**：install 预缓存 shell（含 `_framework/dotnet.js`，版本清单内嵌于此、产物无 `blazor.boot.json`）+ `main.js` 的 `startOfflineWarmup()` 把本次实际加载过的资源 `postMessage` 回填给 SW（SW 只能拦截接管后的请求，首批运行时资源在注册前就已取回）。版本摘要变化只在**下一次导航开始时**清 `sf-assets-v1`（加载中途删会抹掉新一代条目）。`Program.cs` 通过 `StartBrowserAppAsync("out", new BrowserPlatformOptions { RegisterAvaloniaServiceWorker = false })` 显式钉死关闭 Avalonia 自带 `avalonia-sw.js`（12.2.1 默认即 false；勿用 `AppBuilder.With` 传选项，会替换浏览器初始化的选项实例）。新增/改动静态入口文件时同步更新 `sw.js` 的 `SHELL_ASSETS` 与 `ENTRY_SUFFIXES`。
- **DI**：`AddSeatFlowApplication(snapshotBasePath)` 注册应用层服务；壳层再注册
  `INavigationService`/`IFileService`/`IDialogService`/`IDialogGate`/`IShellLayoutService`/`StartupRestoreState`/`MainWindow`/`MainShellViewModel`/`OobeViewModel`（并映射 `IOobeService`）/全部页面 VM。
  `App` 构造参数化（DI + 桌面启动参数），无静态握手。
- **导航**：7 页 `PageKey`（默认入口 `SeatingArrangement`；`Home` 已移除，`FreeformManagement` 并入 `VenueConfiguration`）：
  排座工作台 / 人员管理 / 会场与布局 / 策略配置 / 历史快照 / 设置 / 关于。
  `ViewLocator` 按命名约定解析 VM→View，并按 VM 实例弱引用缓存（切页不重建 XAML）。
  手机档（≤600px）导航为底部 Tab 栏（排座/人员/会场/策略/更多），禁用页在 Tab 与「更多」中隐藏（ADR-015）。
- **启动顺序**：`StartupGuard` 校验环境 → `App.Initialize()` 先设语言再加载 XAML →
  `OnFrameworkInitializationCompleted` 解析壳与首页 → `SetTopLevel` → Watchdog（仅桌面）→
  `ChineseInputNormalizer` → `SafeInitializeAsync()`（启动检查 → 自动导入 → 首启检测/落盘 → 恢复设置 → OOBE 或更新检查）。
  对话框与日志自 M0 起全部构造注入（无 `ViewModelBase.Dialog` 静态状态）。

### 策略管道

fill-in-order 模型：独立策略按 Priority 降序执行（先到先得，无覆盖语义）；依赖策略在 `RandomFillStrategy` 的分配循环内执行。

| 顺序 | 策略 | Priority | 类型 | 作用 |
|---|---|---|---|---|
| 1 | `FixedSeatStrategy` | 100 | 独立 | 锁定固定座位（`IsFixed=true`），后续 `GetEmptySeats()` 自动排除 |
| 2 | `RowShiftStrategy` | 90 | 独立 | 基于同会场同名单最近已保存快照整排循环移动（仅 Grid）；默认禁用 |
| 3 | `HeightPriorityStrategy` | 60 | 独立 | 身高从矮到高优先填前排；未填身高者不参与，默认禁用 |
| 4 | `FrontRowRotationStrategy` | 50 | 独立 | 填充前排座位，Fisher-Yates 随机分布 |
| — | `DeskMateStrategy` | 50（上下文） | 依赖 | 同桌组协调入座（同行且同一实际桌组）；可驱逐 RandomFill 已分配学生，不动先前策略/固定座位；不足时部分入座并警告 |
| — | `GenderRestrictedSeatStrategy` | 45（上下文） | 依赖 | 性别限制座位；不符则重定向到匹配空座，无可用则重掷，耗尽后带警告强制 |
| — | `GenderDeskMateStrategy` | 44（上下文） | 依赖 | 同桌性别搭配：默认男女搭配（可切同性同桌）；性别未知不判定；不符重掷，耗尽带警告强制 |
| — | `NoDeskMateStrategy` | 42（上下文） | 依赖 | 「不为同桌」：同一搭配组内任意两人不互为同桌；组内去重、跨组允许；不符重掷，耗尽带警告强制 |
| — | `NoRepeatDeskMateStrategy` | 40（上下文） | 依赖 | 检查同桌座位的历史同桌重复；重复则重掷，耗尽后带警告强制 |
| 5 | `SnakeOrderStrategy` | 10 | 独立 | 确定性填充：排序规则（名单顺序/姓名/身高/性别）+ 升降序 + 蛇形走向与起始方向，默认禁用 |
| 6 | `RandomFillStrategy` | 1 | 独立+宿主 | 填剩余座位并宿主依赖策略；约束学生（同桌组）优先以减少重掷 |
| 7 | `DefragStrategy` | 0 | 独立 | “扫地僧”：从后排搬无约束学生补前排空缺（可跨列），默认禁用；警告可能使先前策略结果失效 |

**整排移动行为**：作为与随机填充并列的独立完整模式运行，不依赖 `RandomFill`，也不运行挂在 `RandomFill` 下的依赖策略。基准 = 同 `LayoutId` + 同 `DatasetId` 的最近已保存快照（必须内嵌至少一个座位的 Grid 会场布局）；按方向与参数在 Grid 逻辑行列范围内循环移动，当前不存在、新增（基准布局中不存在）或固定座位不进入循环，基准中已存在的空座位参与循环。未找到可用基准时纯随机初始化，并在 UI 层仅这一次自动保存快照；临时修改态跳过自动保存并提示手动保存。后续结果仍需手动保存，上一轮整排移动结果未保存时生成会被提示并阻止，连续生成在该模式下禁用。非 Grid 会场直接阻止生成。因原座位缺座/禁用/已固定给他人而无法安排的学生保留未分配并告警。

**固定座位恒先**：`StrategyExecutionPipeline` 将 `FixedSeat` 排在所有策略之前（即使用户调低其显示优先级），保证 `IsFixed` 先锁定、后续策略不移动固定座位。

**Grid 同桌分组**：`GridLayoutMetadata.DeskGroupWidths` 保存从左到右每桌的列数（单桌 1-6 列），`GridDeskGrouping` 统一解析桌号、桌边界与最大桌宽；旧文件无该字段时回退 `SeatsPerDesk`。会场页“桌面配置”用分桌尺按列划桌（支持点击两端、鼠标拖动、触屏长按后拖动，点击已划分桌组可解除），未分配列保存时按相邻连续段自动成桌（≤6 列一桌，>6 列按 2 列一桌拆分）。桌内间距与桌间距输入已隐藏，但已保存值仍参与预览几何渲染。同桌相关策略与历史提取统一使用实际桌组：同行且同一桌组内任意两人互为同桌；策略配置块的学生选择框数量取当前会场最大桌宽。OOBE 不展示分桌尺，只保留/按列数适配已有分组，新会场使用默认均匀分组。

**声明式策略配置**：只改 `src/SeatFlow.Core/Strategies/Manifests/*.json`，不动 C#（新增参数或新策略仍需 C# 实现并在 `ApplicationFacade` 接线）。
顶层字段：`visible`（是否参与管线与 UI）、`isIndependent`（false=依赖策略）、`manifestVersion`、
`parameters[]`（`NumberInput`/`TextInput`/`ToggleSwitch`/`Dropdown` + `label` 内联 i18n + `defaultValue`/最小最大）、
`codeBlocks[]`（`dataType`: Student/Venue/Both；`displayMode`: Table/ValuePair；`showSeatPosition`、
`showStudentPicker`/`showVenuePicker`、`studentPickerCount`、`studentPickerMultiSelect`（多选，成员存 `Values["members"]`）、`seatsPerDeskFromVenue`（按最大桌宽决定选择框数量）、
`preventDuplicateInRow`/`preventDuplicateAcrossRows`、`loadTrigger`: Both/Any）、
`exclusiveWith`（通用互斥声明，对称生效）。
运行期消息用 `workspace.LogWarning/LogError(strategyId, displayName, messageKey, args)`，
`messageKey` 对应 manifest `messages` 的内联 i18n 字典，结果收集在 `SeatingWorkspace.Messages`。
配置行加载按「有值的选择器才参与匹配」：`dataType: Both` 仅选数据集即加载（会场为通配），再选会场收窄；
学生选择经 `_pendingSelections` 延迟到名单加载后回填。详见 `docs/adr/ADR-006`。
**策略互斥**：`RowShift` 在 manifest 中声明与 `RandomFill`、`FrontRowRotation`、`HeightPriority`、`SnakeOrder`、`Defrag` 互斥（与 `FixedSeat` 不互斥）。策略页启用任一方时自动关闭互斥项并提示；载入手改/导入配置若发现互斥策略同时启用，保留原有策略并关闭声明方（双方都声明时保留优先级高者，同优先级双方关闭），依赖策略一并参与解析；生成前 Application 层先于请求策略过滤做同一归一化，避免非法组合执行。UI 的生成前判定复用 `IApplicationFacade.GetEffectiveStrategySelectionAsync`。详见 `docs/adr/ADR-017`。

### 页面生命周期与横切服务

- `IPageLifecycle`：`OnEnterAsync(ct)` / `OnLeaveAsync()` / `IsDirty` / `InitializationTask`；
  **构造器禁止 fire-and-forget 加载**；`InitializationTask` 进入流程结束即置位、离开换新；
  数据加载成功标志仅在成功时置位（取消/失败下次进入自动重试）。
- `DirtyTracker`：统一 JSON 快照脏检查，勿再手写。
- `IDialogGate`：并发对话框门，替代 `_dialogLock + Task.Delay(150)`。
- `IShellLayoutService`：响应式三档断点 `LayoutTier`（`LayoutBreakpoints`：Desktop >900 / Compact 600–900 / Phone ≤600，ADR-015）。
  桌面内联 ↔ 紧凑右抽屉 ↔ 手机全屏覆盖由 `SideDrawerState` 复用；命令栏文字仅桌面显示（`CommandTextVisible`），
  紧凑档混合按钮收 `sf-icon`，手机档为「标题 + 图标 + `⋯` 溢出菜单」；对话框按宿主/视口钳制（`DialogSizing`）。
- `IOobeService` / `OobeViewModel`：首次设置（OOBE）状态机，覆盖在 `MainView` 内，不新增 `PageKey`；`IsActive = IsVisible || IsHandoffVisible`。
- `WatchdogService`：45s UI 挂起检测（仅桌面），UI 线程须定期 `Ping()`（`App.axaml.cs` 的 DispatcherTimer）。
- `SeatingCanvas`：自绘 `Control.Render` 画布（Grid/Polar/Freeform 统一几何命中；拖拽/交换/平移/缩放/方向键虚拟焦点内置）。

## 关键模式与约定

- **MVVM**：CTK 源生成器（`[ObservableProperty]` / `[RelayCommand]` / `[NotifyPropertyChangedFor]`）+ ReactiveUI（新代码优先）。
  所有 VM 继承 `ViewModelBase`；`IDialogService` 与 logger 构造注入，无对话框场景传 `NullDialogService.Instance`。

```csharp
protected Task<bool> SafeExecuteAsync(Func<Task> action, string? errorTitle = null)
protected Task<bool> SafeExecuteAsync(Func<CancellationToken, Task> action, TimeSpan timeout, string? errorTitle = null)
public virtual Task<bool> CanLeaveAsync()   // NavigationService 离开页面前调用
```

  长任务（导入/导出）优先用超时重载，超时值需远小于 Watchdog 45s 阈值。
- **主题与令牌**：方向 B「方格纸」。颜色/间距/圆角/字阶只用 `Resources/Tokens/` 令牌
  （`{DynamicResource Sf*Brush}` / `{StaticResource SfSpace*/SfRadius*}`），**禁止硬编码色值**；
  明暗双主题同等维护；组件样式在 `Styles/Components.axaml`（`sf-*` 类）。详见 `docs/presentation/Design_Spec.md`。
- **XAML**：根元素必须 `x:DataType`（全量编译绑定，`ReflectionBinding` 实际使用为 0）；
  图标 `<fic:FluentIcon Icon="{x:Static ficEnum:Icon.X}" FontSize="18"/>`；
  转换器在 `BoolConverters` / `ValueConverters`；**DockPanel 的 `Dock` 子元素必须在填充子元素之前**。
- **行为**：`ChineseInputNormalizer`（全角→半角）；`FileDropHandler`（全局文件拖放，Tunnel 事件路由到 `IFileDropHandler`）。
  拖放路由：SeatingArrangement `.seatsets`（`SeatSetsImportHelper`）、MemberManagement `.csv/.xlsx/.json`、
  VenueConfiguration `.csv/.json`、Settings `.seatsets`。新页面支持拖放 = 实现 `IFileDropHandler` 三个成员。
  详见 `docs/presentation/DragDrop.md`。
- **新增页面**：`PageKey` 加枚举 → 建 `XxxViewModel` / `XxxView.axaml`（设 `x:DataType`）→ `Program.cs` 注册 →
  `MainView.axaml` 侧栏加入口（桌面 `MainWindow` 复用同一外壳）。
- **后端地址**：客户端所有后端 API 调用的**唯一来源**是 `SeatFlow.Core.SeatFlowEndpoints`
  （`ApiBase` = `https://api.seatflow.work/api/` + `TelemetryUrl`/`ReleaseNotesUrl`/`OnlineLaunchUrl`）。
  **禁止**在别处硬编码域名；apex `seatflow.work/api/*` 只是过渡期 Worker 反代，不是客户端入口。
  例外：`src/SeatFlow.Browser/wwwroot/main.js` 是静态资产，无法共享 C# 常量，保留一处字面量并注释互指。
- **对话框窗口**：`DialogWindow` / `InputWindow` 按钮用 `Content="{x:Static}"` 属性语法；
  `Window` 子类中 `Resources` 指 `Window.Resources`，须用 `Lang.Resources.Xxx` 全名。

### i18n

`.resx` 三文件：`Resources.resx`（zh-CN 中性）/ `Resources.en-US.resx` / `Resources.Designer.cs`（手工维护）。
键名 `{Page}_{Element}` PascalCase，格式串用 `{0}`。XAML 仅属性语法 `{x:Static lang:Resources.Key}`；
C# 用 `Resources.Key`；内置策略等字典文案走 `LocalizeHelper.Resolve(dict)`（内联 i18n）。
**非 resx 的内联 i18n 数据文件**：`Data/about.json`（按语言分组的标量）与 `Data/tips.json`
（单数组 + 每条 `text` 为语言字典，工作台空态提示，经 `Helpers/TipCatalog` 读取，同样走 `LocalizeHelper.Resolve`）。
工作台那条提示以 `tips.json` 为准，resx 的 `Seating_GenerateHoldInlineTip` 只在数据缺失时兜底，改文案时两处都要看。
**新增/修改 key 一律用脚本**（自动同步三文件，备份在 `Lang/.backup/`）：

```bash
python3 scripts/i18n.py list | check | sync
python3 scripts/i18n.py add KEY --zh "中" --en "EN" | modify | rename OLD NEW | delete KEY
python3 scripts/i18n.py export -o t.csv | import t.csv --dry-run|--force
```

### 脚本工具

完整参考 `scripts/ToolsCollection.md`。`scripts/version.py` 管理 15+ 处版本一致性
（`show`/`check`/`bump-app`/`bump-file`/`bump-strategy`/`sync`；`bump-file` 自动同步 Model 类）。
`scripts/build/publish.sh` 多平台发布，`scripts/build/clean.sh` 清理（PowerShell 变体已移除，Windows 上用 Git Bash / WSL），`scripts/release/release.py` 发布编排
（读根目录 `RELEASE.md` 作为 Release body）；`scripts/ci/` 发布流水线辅助（`fetch_previous.sh` 预发布
delta 基础、`sync_velopack_history.py` 稳定版从 OSS 同步打包历史、`stage_velopack_artifacts.sh` 暂存
本次产物、`verify_pages_project.py`/`stage_web_pages.py`/`resolve_pages_deployment.py`/`verify_web_pages.py`
在线版 Pages 预检/暂存/解析/冒烟），详见
`.github/docs/RELEASE_FLOW.md`；`scripts/ui-inspect/` 无头 UI 查看/交互/性能采样工具链。
**CI 不依赖 Actions 缓存**：禁止缓存 `~/.nuget/packages` 与发布产物目录，依赖与打包历史每次
重新获取；key 不得含 `github.run_id`（key 已存在不覆盖，滚动 key 只会让条目净增）。
**`upload-artifact` 必须显式设 `retention-days`**（默认 90 天会让 4 RID × ~150MB 的安装包长期占用
Actions storage）。理由与约束见 `.github/docs/RELEASE_FLOW.md` 第七节。CodeQL 走仓库内
`.github/workflows/codeql.yml`（advanced setup，仅 C#、`build-mode: manual` + `trap-caching: false`、
PR + 每周定时），**禁止改回 default setup**（每 push 每语言新建一条 overlay 缓存）。
脚本测试：`cd scripts && python3 -m pytest tests/ -v`；SW 导航缓存另有
`node --test scripts/tests/test_sw_navigation_cache.mjs`（CI 由 `.github/workflows/scripts-tests.yml` 在
`scripts/**`、`wwwroot/**` 或自身工作流变更时运行）。
App 版本唯一来源是根目录 `version.json`（`commitId`/`buildDate` 由构建脚本生成，勿手改）。

## 数据、文件与迁移

**数据目录**（OS 标准；`AppSettings.DataDirectory` 可覆盖）：
Windows `%APPDATA%\SeatFlow\` / Linux `~/.local/share/SeatFlow/` / macOS `~/Library/Application Support/SeatFlow/`。
结构：`AppSettings.json`、`Logs/`、`Venues/*.venue.json`、`Rosters/*.roster.json`、
`Assignments/{venueId}/{yyyyMMdd}/*.json`、`StrategyConfig/{strategyId}[/*].config.json`。

**xlsx 恢复载荷**（工作台「导出 → 导入结果」的往返契约，详见
`docs/superpowers/specs/2026-11-28-xlsx-workspace-recovery-design.md`）：
- 布局导出把「会场 + 名单（含学生 ID）+ 格子→座位映射 + 导出时分配」写进**隐藏工作表** `seatflow`：
  `A1` magic `SEATFLOW-RECOVERY-1`、`A2` 载荷 SHA256、`A3..` 为 `base64(gzip(payload))` 分块（单格 ≤ 30000 字符）。
  布局导出的 `Metadata` 工作表已并入载荷，**不要再单独写**；`Seating` 表结构与打印设置不得改动。
- 载荷一律取自内存（`_currentLayout` + `_currentWorkspace.Students`），**不读磁盘原文**；哈希走 `ContentHashHelper` 与仓储同口径。
- 名单内重名用单元格零宽标记（`U+2063`+12 位二进制+`U+2063`）消歧；任何持久化文本写入前必须 `ZeroWidthMarkCodec.Strip`。
- 导入以**表格可见文本**为准；结构（行列数/表名）变动即拒绝；会场永不覆盖（缺失才写、哈希一致跳过、不同则告警），名单不同写副本。
- 入口顺序固定：命令 → 确认框（只认 SeatFlow 产物）→ 未保存三键 → 文件选择 → 解析 → 三选（临时修改 / 导入数据 / 取消）；拖放路径跳过确认框。
- 临时修改态（仅内存）下点「保存」会先补写会场/名单再写快照；快照 `venueFile`/`venueHash` 由 `_currentLayout` 序列化，勿改回读仓储原文。

**文件版本**（`src/SeatFlow.Infrastructure/Migration/file_versions.json`，运行时 `FileVersionInfo.GetCurrentVersion`）：

| 类型 | 版本 | 包装类 |
|---|---|---|
| Venue | 1.1 | `VenueFile` |
| Roster | 1.1 | `RosterFile` |
| Snapshot | 1.0 | `SeatingSnapshot` |
| VenueInfo | 1.0 | `VenueSnapshotInfo` |
| AppSettings | 1.2 | `AppSettings` |
| StrategyConfig / StrategyDatasetConfig | 1.0 | 同名 |

**迁移规则**：加载时读 `JsonNode` → `FileMigrationService.Migrate`（仅向前）→ 反序列化。
新增字段有合理默认值就**不要**写迁移器；仅当「不转换会出错/丢信息」才写（格式重排、语义变化、重命名、结构重组）。
新增迁移器：`Migration/Migrators/{FileType}Migrators.cs` 内嵌 `IFileMigrator` 类 → `ServiceCollectionExtensions` 注册 →
`file_versions.json` 升版 → 同步 Model 默认值 → 加测试（可用 `scripts/version.py bump-file` 自动同步）。

**JSON 约定**：camelCase；**例外 `AppSettings.json` 用 PascalCase**（`SaveAsync` 走 `JsonOptions.WriteIndented`，
未设命名策略），故读写/迁移该类文件的键名查找必须同时兼容 `Version`/`version`、`Telemetry`/`telemetry`；
`ClassroomLayoutDefinition` 同时写 `layoutType`（数字）与 `layoutTypeString`（迁移器读字符串）；
座位多态用 `SeatJsonConverter` 的 `Type` 判别字段；`Obstacle.Label` 是可选门名（`label`，`null` 不写出，旧文件缺字段回退「门 N」）；`VenueFile`/`RosterFile.ContentHash` 保存时计算 SHA256
（学生数据哈希排除 `importedAt`/`originalFileName`；**Roster 落盘保留导入顺序**，`StudentsHash` 仍按 Id 排序计算以保证顺序无关）。
Grid 座位按**行主序**生成（RandomFill 逐行填充的前提）。

**快照**：创建时把完整布局嵌入 `Metadata["venueLayout"]`（预览自包含，会场被删/改不破坏旧快照）；
`venueHash` 对比现行会场做完整性提示（会场删除=红、布局变更=黄、数据变更=黄并高亮）；回滚前按完整性弹窗恢复/导入会场。
`AppSettings.MaxSnapshotsPerVenue`（默认 30，0=不限）超限自动删最旧。
**整排移动快照契约**：读取同会场 + 同名单的最近已保存快照，排除带 `snapshotKind=rollbackBackup` 的回滚前自动备份；最新匹配快照缺少嵌入会场布局，或嵌入布局不是至少一个座位的 Grid 时视为无可用基准（不回溯旧快照）。首次无基准的随机初始化由 UI 自动保存一份快照（临时修改态跳过）；后续移动不自动保存，待用户手动保存。整排移动按嵌入布局的座位集合识别新增座位（不参与循环、保持为空）。回滚完成会写入一份带 `snapshotKind=rollbackResult` 的恢复态普通快照（可作下次基准），使下一次整排移动以回滚后的可见状态为基准。

**会场**：编辑保存时按位置复用座位 ID（`(Row,Column)` / `(Ring,Angle)` 映射），避免快照 `SeatAssignments` 失效。新建会场统一由 `VenueLayoutDefaults` 提供 Grid 默认参数（OOBE 与会场页一致），ID 为 8 位、名称为 `新会场_<id>`。列表摘要轻量解析名称/布局类型/座位数（`VenueSummary`），不反序列化座位。Grid/Polar 门在会场页按「选择门的位置」进入点击模式（点预览放门/点已有门删除，列表内联改名或垃圾桶删除；门名存 `Obstacle.Label`，门 Id 往返复用；门列表非空时新门默认名递增、清空全部门后从「门 1」重来）；门只允许放在座位区（含内部过道）之外，门模式下座位区覆盖 `SfDoorMaskBrush` 模糊蒙版（Polar 圆盘按座位/讲台内容范围裁剪），点击蒙版内不新增、已有门仍可点击删除；点击可落在当前板面外的画布留白，预览板面会按包含门的包围盒自动扩展（删除外扩门后收回）。门模式与禁用座位拾取互斥，保存/切换布局/切换或新建会场/离开页面都会退出模式。预览在编辑区实际宽度 ≥900px 时固定于右侧（配置列独立滚动），窄屏在配置下方；窄屏进入两种选择模式会把整张预览卡片（标题、提示与画布）滚入视口。Freeform 坐标表（含门的坐标编辑）保持不变。

**名单数据集**：点选即加载（无 Load 按钮）；脏检查 = `DirtyTracker` + `IsNewStudentDirty`；
切换数据集走三键对话框（保存/放弃/取消），取消经 `_suppressDatasetLoad` 回退；导入数据无 ID 时保存走另存（`RenameSaveAsync`）。

**OOBE**：`OobeView`（MainView 覆盖层）+ `CoachMarkOverlay`（交接卡）；
首启/`.seatsets` 自动导入/设置页重跑均走 `OobeViewModel`，真实写入数据集与会场；
`IsFirstLaunch` 在首启时落盘 true，完成/跳过/首次生成成功才置 false。
详见 `docs/ONBOARDING_GUIDE.md`、`docs/adr/ADR-016`。

**页面开关**：`Data/page_navigation.json` 控制页面启用；禁用页在 `MainShellViewModel` 加属性，
侧栏用 `Opacity`（非 `IsEnabled`，否则 ToolTip 失效）+ `ToolTip.Tip` 绑定，提示键 `Nav_{Page}Disabled`。

**已知陷阱**：
- `VenueConfiguration.NewVenue()` 必须先取消在途 `SelectVenueAsync`（`_selectVenueCts`），否则异步加载会覆盖重置后的状态。
- About 页版本 = `about.json` 版本 + `GitCommit.Hash`（MSBuild 构建时生成，不入库）。
- 确定性构建：`Deterministic=true` + `PathMap`，同源码产出同哈希。

## 文档

- `docs/INDEX.md` — 文档地图与联动规则，**修改文档前先读**。
- 其他关键文档：`ARCHITECTURE.md`、`docs/Phases.md`、`CONTRIBUTING.md`、`CHANGELOG.md`、
  `docs/UI_REFACTOR.md`（UI 重构记录）、`docs/presentation/Design_Spec.md`、`docs/presentation/DragDrop.md`、
  `docs/presentation/Fluent_Icons.md`、`docs/WebDeployment.md`、`docs/ONBOARDING_GUIDE.md`、
  `docs/StrategyDataResilience.md`、`docs/adr/`（ADR-001 ~ ADR-017）。
