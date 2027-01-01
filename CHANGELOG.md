# Changelog

格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

## [Unreleased]

## [2.6.0] — 2027-01-01

### Added
- **Grid 会场支持不同列数的同桌**：会场页桌面配置新增“分桌尺”，每列一格，连续列可合并为一桌（单桌最多 6 列）；支持点击区间两端、鼠标拖动、触屏长按后拖动成桌，点击已划分桌组可解除为未分配列，保存时按相邻连续段自动补全（≤6 列一桌，>6 列按 2 列一桌拆分）。桌组由 `GridLayoutMetadata.DeskGroupWidths` 保存，旧 `SeatsPerDesk` 仅作兼容回退；同桌相关策略与历史同桌提取统一按“同行且同一实际桌组”判定（同组任意两人互为同桌），策略配置的学生选择框数量取当前会场最大桌宽。
- **整排移动（RowShift）策略**：以同会场、同名单的最近已保存快照为基准，按「向前 / 向后 / 斜前左 / 斜前右 / 斜后左 / 斜后右」及可配置排数/斜移列数整排循环移动学生；仅支持 Grid 会场。无可用基准时纯随机初始化并仅这一次自动保存快照；上一轮移动结果未保存时阻止再次生成，连续生成在该模式下禁用。固定座位、禁用座位、新增座位和名单增减均有明确处理。
- **通用策略互斥声明**：manifest 新增 `exclusiveWith`。策略页启用任一方时自动关闭互斥策略并提示；载入手改/导入的冲突配置或生成前发现冲突时，保留原有策略并关闭整排移动。整排移动与随机填充、前排轮换、身高优先、蛇形顺序、碎片整理互斥，固定座位不受影响。

### Changed
- **隐藏会场页“桌内间距”和“桌间距”配置项**：仅隐藏输入控件，已保存的间距值继续保留并参与预览几何渲染，排座行为不受影响。
- 策略 pipeline 文档、ADR-017 与相关页面说明同步整排移动及互斥口径。
- **互斥解析统一入口**：Application 新增 `GetEffectiveStrategySelectionAsync`，在请求策略过滤前完成可见独立/依赖策略的互斥归一化；工作台生成前判定改用该结果。策略执行成功改为记录结构化执行事实（`WasStrategyExecuted` / `WasStrategyBootstrapped`），UI 不再用消息键推断状态。
- **固定座位恒先执行**：即使策略页把 `FixedSeat` 的显示优先级调低，管线仍先执行它，保证固定座位锁定后再运行其它策略。
- **整排移动生成态改为工作区上下文**：基准快照与 Grid 行列范围存到本次 `SeatingWorkspace.Context`，不再写在 DI 单例策略字段上，消除跨次生成残留与手动清理。
- **策略列表禁用态**：自身禁用的独立/依赖策略、以及宿主（`RandomFill`）未启用时的依赖策略行改用灰底并弱化文本，同时显示“已禁用”或“宿主未启用”状态提示；宿主重新启用后外观即时恢复。
- **依赖升级**：FluentIcons.Avalonia 2.1.345 → 2.1.348（合并远端 PR #96）；Wrangler 4.177.0 / miniflare 5.20261217.1 维持最新，`scripts/ci/pages-deploy/package.json` 通过 `overrides.ws = 8.23.4` 覆盖 miniflare 锁定的 `ws 8.23.1`，修复 4 个高危 DoS 告警；其余 NuGet 依赖均为最新（`SeatFlow.Presentation.Tests` 继续锁定 xunit.v3 3.2.2）。
- **开发与构建**：消除测试项目 xUnit 分析器警告（52 处，去重后）并执行全量 `dotnet format`；会场页分桌尺提示补充“双击以选中单格，按住移动以多选”。

### Fixed
- 整排移动策略页启用互斥项后，点击“保存当前”也会一并保存被自动关闭的互斥策略，避免界面与实际落盘不一致。
- 非 Grid 会场/其它生成失败时恢复 facade 的当前工作区、会场与名单指针，避免失败路径留下与画布不一致的半成品状态。
- 回滚前自动备份快照加 `snapshotKind=rollbackBackup` 标记，整排移动基准选择会跳过它；回滚完成后保存带 `snapshotKind=rollbackResult` 的恢复态普通快照，保证下一轮以回滚后的可见状态为基准。
- 整排移动首次自动保存遇到 xlsx“临时修改态”时跳过并提示手动保存，避免生成孤儿快照；自动保存失败时保留未保存状态并阻止下一次生成。
- 整排移动因原座位缺座、禁用或已固定给他人导致学生未安排时显式告警；位移步长为行列数倍数导致原地不动时改为独立提示，不再误报“没有可移动座位”。
- 工作台读取策略状态异常或返回空结果时 fail-closed 阻止生成；整排移动的 Grid 支持判定统一到 `RowShiftSupport`，并支持无 `LayoutId` 的 request-only Grid 请求与空 Grid 会场。整排移动生成前按当前会场 ID 刷新布局，避免会场从 Polar 改为 Grid 后仍用旧布局误阻止。
- 最新匹配快照的嵌入布局为 0 座位或非 Grid 时视为无可用基准并随机初始化；已保存的整排移动结果上的手动微调不再误触发“上一轮结果未保存”拦截。
- 数字参数读取同时兼容内存 `double/float/decimal` 与持久化 JSON 小数（四舍五入）；同时补齐前排轮换 `HistoryWindowSize` 参数的读取与应用，修复保存后即时应用及重新加载时的参数丢失问题。

## [2.5.2] — 2026-12-27

### Added
- **会场页门位置改为点击放置**：Grid/Polar 的门配置列表去掉 X/Y 坐标输入，入口按钮改为「选择门的位置」→「完成」；门模式给座位区（含内部过道）覆盖模糊蒙版，门只能放在会场四周（当前板面外的画布留白也可，预览板面按包含门的包围盒自动扩展，删除外扩门后收回）；Polar 圆盘蒙版按座位/讲台内容范围裁剪，半圆等部分角度布局不再越出板面；点击四周留白以点击点为门中心放置 36×24 的门，点击已有门（含蒙版内旧门）或列表垃圾桶删除，列表中可内联自定义门名。门名持久化到 `Obstacle.Label`（旧文件无字段回退「门 N」，删除部分门后不重排已有默认名；清空全部门后新门从「门 1」重新开始，否则继续递增），门 Id 保存时写回；保存、切换布局、切换/新建会场、离开页面都会退出模式，门模式与禁用座位拾取互斥
- **会场页宽屏并排预览**：编辑区实际宽度 ≥900px 时预览固定在配置右侧（右列约占 40%，限制 380–520px；配置列独立滚动，预览高度随视口自适应且最小 380px）；窄屏预览保持在下方。窄屏进入禁用座位/门放置模式时自动滚动到预览卡片（保证标题、提示与画布可见），宽屏、退出模式、保存/切换布局不滚动
- **在线版站点加固文件**：新增 `wwwroot/_headers`（全站 `X-Robots-Tag: noindex, nofollow`、`X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`、`Cache-Control: no-cache`，显式 `application/wasm` 与 `application/manifest+json`，`_framework/*.wasm|dat` 1 年 immutable；移除 Pages 默认 `Access-Control-Allow-Origin`，与旧 Worker 静态响应一致；`_framework/*.dat` 声明为 `application/wasm` 以触发 Cloudflare 自动压缩）、顶层 `404.html`（关闭 Cloudflare Pages 的 SPA 回退，缺失路径/资源返回 404 而非 200 HTML，返回首页指向 `/`；配色注明镜像 `app.css` 令牌）与 `robots.txt`（`Disallow: /`）。三个文件不进入 SW 入口列表，也不在 `SHELL_ASSETS` 预缓存。
- **Pages 发布脚本与测试**：新增 `scripts/ci/stage_web_pages.py`（跳过 `.br`/`.gz`/`.map`，校验必需文件、20,000 文件 / 25 MiB 上限与 `_framework` 的 10 位内容指纹；先写同级临时目录，校验/复制失败保留旧输出，替换过程并非原子交换；`--clean` 仅清理本脚本写入同级归属标记的旧输出；IO 异常转统一错误）、`scripts/ci/verify_web_pages.py`（对本次 production 部署 URL 做只读冒烟；检查 `.dat` 压缩、X-Frame-Options/nosniff；根路径在 `--wait-seconds` 内重试 404/5xx/连接错误与响应体读取错误；HTTP 不符合预期后不再连带断言）、`scripts/ci/verify_pages_project.py`（构建前预检 Pages 项目并输出归一化 API 基址）与 `scripts/ci/resolve_pages_deployment.py`（解析 Wrangler JSONL，校验 production/main/项目/commit 与部署 URL 形态）。相应测试见 `scripts/tests/test_*_web_pages.py`、`test_verify_pages_project.py`、`test_resolve_pages_deployment.py`。
- **脚本测试接入 CI**：新增 `.github/workflows/scripts-tests.yml`，在 `scripts/**`、`wwwroot/**` 或自身变更时运行 `cd scripts && python3 -m pytest tests/ -v` 与 `sw.js` 导航缓存 Node 测试（新增 `scripts/tests/test_sw_navigation_cache.mjs`，用 vm 加载真实 SW 验证根键/308/非根 HTML/子路径作用域的写入条件；另新增 `_headers`/404 静态约束测试）。
- **Wrangler 依赖锁定**：新增 `scripts/ci/pages-deploy/package.json` 与 `package-lock.json`，固定 Wrangler 4.177.0 及传递依赖的完整性；工作流改用 `npm ci --prefix scripts/ci/pages-deploy`，不再运行时 `npx` 下载。

### Changed
- **在线版（Web/WASM）发布链路迁移到 Cloudflare Pages Direct Upload**：正式版桌面发布成功后，`publish-web.yml` 先在构建前预检 Pages 项目（`verify_pages_project.py`；必须为 Direct Upload、production branch `main`；`CF_API_BASE` 支持裸域名或 `/client/v4`，归一化后同时传给 Wrangler 的 `CLOUDFLARE_API_BASE_URL`）→ 构建 `SeatFlow.Browser` → `npm ci` 安装锁定 Wrangler → `stage_web_pages.py` 暂存 → Direct Upload 到 `seatflow-online` → `resolve_pages_deployment.py` 从 `WRANGLER_OUTPUT_FILE_PATH` 指向的 JSONL 读取最后一条 `pages-deploy-detailed`（校验 production/main/项目/commit 与 URL 形态；不再通过 Pages API 轮询或比较部署 ID，也不再把 `canonical_deployment` 当回滚基线）→ `verify_web_pages.py` 冒烟。**首次 production 部署已于 2026-12-27 通过 `workflow_dispatch` 成功，同日完成域名切换**：`https://online.seatflow.work` 已由 Pages 承载（Pages 自定义域 active、代理 CNAME → `seatflow-online.pages.dev`）；旧 Worker/KV/OSS 保留 30 天冷备。固定别名 Bulk Redirect 尚未配置（待账户级 Bulk URL Redirects/Filter Lists 写权限）。官网项目 `seatflow-web`、桌面自动更新（`download.seatflow.work` → `oss-proxy` → OSS）与 `installer-proxy` 不变；`workflow_dispatch` 由 gate 限制只允许 `main`，不新增 PR 预览。
- **移除旧在线版 Worker/OSS/KV 发布链路与凭据**：`online_worktable` Worker + OSS `online_worktable/` + KV `current` 的上传、完整性校验、KV 切换、旧版本清理与 `.br` 校验全部废弃；删除 `scripts/ci/upload_web_oss.py`，`publish-web.yml` 不再执行这些步骤，`.br` 改由 Cloudflare 自动压缩。`CF_PAGES_API_TOKEN` 是 GitHub Environment `PAGES` 的环境级 secret（权限只需 `Cloudflare Pages: Edit`），`CF_ACCOUNT_ID` 仍是仓库级 secret；`PAGES` 环境只允许 `main`，仓库级不含 Pages token；旧 `CF_API_TOKEN` 继续用于 Workers/KV（含迁移冷备），不扩权给 Pages。切换后 30 天内旧 Worker/KV/OSS 对象作为冷备（`CF_WORKER_SCRIPT` 当前为 `oss-proxy,online_worktable,installer-proxy`，期间保留 `online_worktable` 且不再发布新版本），30 天后改为 `oss-proxy,installer-proxy` 并删除旧对象与证书；回滚改为 Dashboard/API 回滚 Pages 生产部署（保留最近 100 个、30 天内），不再有 `--switch-only` 回滚命令。失败提示改为单一 Failure hint，按步骤 outcome 区分部署失败、部署成功但未确认 production、已确认 production 后解析/冒烟失败与部署前失败，并说明首次部署无上一版本可回滚。
- **CI 冒烟与固定别名重定向**：Cloudflare Bot 管理会拦住 GitHub Runner 对自定义域的请求（旧冒烟因此全程 403），新冒烟只打本次 production 部署的 `*.pages.dev` 随机 URL；`verify_web_pages.py` 根路径在 `--wait-seconds` 内重试 404/5xx/连接错误，403/429 仅在尚无真实失败项时告警并跳过（已有失败仍非零）。固定别名 Bulk Redirect（2026-12-27 待配置）：Source `seatflow-online.pages.dev` → Target `https://online.seatflow.work`、301，勾选 Preserve query string + Subpath matching + Preserve path suffix，**Include subdomains 必须关闭**（否则 `<short_id>.seatflow-online.pages.dev` 部署 URL 也会被 301，后续 CI 冒烟失败；这是 Pages 官方 Bulk Redirect 指南的例外）；`pages.dev` 不在后端 CORS 允许列表内，不作生产入口。
- **文档**：`docs/WebDeployment.md` 补充状态口径（首次部署成功、2026-12-27 完成切域、Bulk Redirect 待配置）、Pages 预检/部署/JSONL 解析、`.dat` 压缩、切域 DNS 只读 `100::` 记录清理、Bulk Redirect 精确参数、自定义域受区域级安全头/浏览器缓存设置覆盖的现状、PWA 人工验收清单与 30 天冷备（含紧急切回）；`.github/docs/RELEASE_FLOW.md` 同步工作流/凭据/脚本说明，并新增 `scripts-tests.yml`、Wrangler 锁文件与新的失败提示说明；`RELEASE.md` 的在线版一节去掉旧 OSS/KV 描述并改为 Pages 口径；`AGENTS.md` 更新 PWA 摘要、脚本列表与脚本测试 CI；`scripts/ToolsCollection.md` 同步 stage/verify 语义、补充新脚本与 Wrangler 锁说明并修复多余代码围栏；`rotate_worker_secrets.py` / `release.py` / `config.json.example` 的 `CF_WORKER_SCRIPT` 示例补上 `installer-proxy`；`docs/superpowers/specs/2026-11-08-api-base-migration-design.md` 末尾加 CORS 缺口已关闭的实施期注记；`docs/superpowers/specs/2026-12-09-web-pwa-design.md` 末尾加实施期注记。
- 门模式入口/完成按钮与模式提示文案；禁用座位非模式提示由「点击后在下方预览中点选座位」改为中性表述「在预览中点选座位」，新增「门仅能放置在会场的四周；点击留白放门，点击已有门删除」提示
- `Obstacle` 新增可选 `Label`（JSON `label`，`null` 不写出）；仅门使用，`VenueFile` 仍为 1.1、无迁移器。旧门首次保存会写入默认名，因此对应 `venueHash` 可能变化，快照完整性按现有逻辑提示
- **依赖升级**：Avalonia 12.2.2、EPPlus 8.7.4、FluentAssertions 8.12.1、Markdig 1.8.0、OpenTelemetry 1.22.0。

### Fixed
- **Cloudflare Pages 下 PWA 离线回退与 `/index.html` 重定向**：Pages 把 `/index.html` 308 重定向到 `/`，SW 原先把导航响应缓存到 `./index.html` 并在离线时回退该键；现导航缓存/回退改用根键 `'./'`，且只在 `response.redirected === false` 且导航路径为作用域根（根部署 `/`、子路径部署为 `/sub/`）时写入，避免把 308 响应或其它 HTML 路由存成启动页。`SHELL_ASSETS` 移除 `./index.html`；缓存名 `sf-shell-v1`/`sf-assets-v1`、版本清单探测与指纹资源 cache-first 逻辑不变。
- **Pages 冒烟在部署未就绪时不再立即失败**：`verify_web_pages.py` 的根路径等待对 404、5xx 与连接错误在 `--wait-seconds` 内轮询重试；403/429 只有在尚无真实失败项时才按 Cloudflare 挑战跳过，挑战前已有失败项仍非零退出。
- **`.dat` 在 Cloudflare Pages 上不再漏压缩**：`_framework/icudt_*.dat` 默认 MIME 为 `application/octet-stream`，不在 Cloudflare 自动压缩白名单，导致 `.dat` 未压缩；`_headers` 将其声明为 `application/wasm` 后恢复 Brotli/Zstd 压缩，冒烟新增 `.dat` 压缩与缓存头检查。
- **Pages 脚本边界加固**：`verify_web_pages.py` 将响应体读取异常按连接错误返回（根路径可重试）、HTTP 状态不符时停止后续断言、补 `.dat` 与安全头检查；`stage_web_pages.py` 捕获 OSError 并以统一错误退出；`--clean` 仅清理带归属标记的旧输出。

## [2.5.1] — 2026-12-13

### Added
- **设置页「存储」新增数据统计与删除数据**：存储卡片多两行——「删除数据」按钮（`sf-danger`，三类数据皆空时禁用）与「数据统计」（`名单 N 个 · 会场 M 个 · 历史快照 K 条`，每次进入设置页刷新）。删数据先弹类别选择对话框（复用 `.seatsets` 的类别选择 UI：会场布局 / 学生数据集 / 座位快照默认勾选，「应用设置」可选但默认不勾选，隐藏「策略配置」，标题为「选择要删除的数据」、确认按钮为「删除所选」、红字警示「删除后无法恢复」），确认后按「快照 → 名单 → 会场 → 应用设置」顺序逐项删除并回报各类条数；删除后统计自动刷新、各页列表缓存失效（`App.RefreshAfterImportAsync` 新增 `navigateToWorkbench` 参数，删除时留在设置页），工作区回到空态。**勾选应用设置**会删除 `AppSettings.json`：主题/语言立即回默认、设置页表单同步回默认值，下次启动重新走首次设置引导（结果提示里单独说明）；策略配置仍不提供勾选（删它会让运行期策略实例与磁盘配置不一致）
- **浏览器端保留「存储」卡片**：此前整张卡片按平台隐藏，现在只隐藏「数据目录」一行（路径与「打开当前数据目录」都只对桌面有意义），快照上限、删除数据与统计两端都可用

### Fixed
- **删除数据对话框不会一次 Enter 就清空全部**：复用类别选择对话框时，确认按钮原本写死 `IsDefault="True"`，而删除模式默认三类全选——对话框一出现按 Enter 就会执行不可恢复的全量删除。现在删除模式不设默认按钮（`IsDefault` 绑定 `!IsDelete`），且没有任何勾选时确认按钮禁用（`IsEnabled` 绑定 `IsAnySelected`，相关计算属性补齐了变更通知）；导出/导入保持「确定」为默认按钮不变
- **删除失败或取消时统计不再停留在旧数字**：删除是逐条循环，中途失败/取消前已有一部分落盘；统计刷新移到 `finally`（成功/失败/取消都对齐真实剩余量），失败时提示「部分数据可能已被删除」而不是笼统的「删除失败」
- **统计读取失败不再永远显示「正在统计…」**：`StatisticsLoaded` 布尔改为 `DataStatisticsState`（Loading/Loaded/Failed）三态，失败显示「统计不可用」；删除入口在统计不可用时仍保持可用（读不到 ≠ 没有数据）
- **工具板块按钮不再裁字**：设置页「工具」卡片里「导出数据」「导入数据」按钮是 26px 高的 `sf-sm` 按钮，却又写了 `Padding="12,6"`，内容区只剩 12px 而「图标 + 文案」需要 19px，文字底部被裁。改为沿用 `sf-sm` 自带的内边距（删掉局部 `Padding`），并加布局回归测试（断言竖向内边距为 0 且文案 `Bounds.Height` 等于 `DesiredSize.Height`）
- **导入/删除数据后「会场与布局」页仍显示旧列表**：`VenueConfigurationViewModel` 的 `_venuesLoaded` 只加载一次、又不在导入后的缓存失效清单里，导入或删除会场后进入该页看到的仍是旧数据（点进去才发现会场不存在）。新增 `InvalidateData()` 并加入 `App.RefreshAfterImportAsync` 的失效清单
- **测试筛选语法文档更正**：`AGENTS.md` / `CONTRIBUTING.md` 原写 `dotnet test --filter "FullyQualifiedName~Xxx"`，但该写法只对 xunit.v3 4.x 的三个工程有效；`SeatFlow.Presentation.Tests`（锁定 xunit.v3 3.2.2）不认 `--filter`，需 `--filter-class` / `--filter-method`。两处文档已按工程分别写明

### Changed
- **生成按钮的长按连续生成不再被忽视**：排座工作台命令栏与空态欢迎卡两颗生成按钮悬停时文案换成「长按连续生成」（`Press & hold me`），按下后底色在 400ms 内渐进加深、封顶于 `SfAccentStrongBrush`（浅色更深一档 / 暗色跟随令牌更亮一档，松开 120ms 回弹），颜色到最深与长按成立同一刻；长按一旦成立即收回悬停文案，表示已在连续生成。禁用态（`CanPressGenerate=false`）不换字；紧凑/手机档命令栏按钮图标化、没有文案可换，提示回落到原有 tooltip。键盘/读屏用户经 `AutomationProperties.HelpText` 拿到同一句说明
- **按下渐深的实现边界**：新增 `MotionTokens.Hold`（400ms）并让 `HoldRepeatButton.HoldDelay` 默认值引用它（两者不再各写一个 400，长按手感与动画节奏同步评审）；新样式块 `sf-hold` **必须留在 `sf-primary` 的 `:pressed`/`:pointerover` 模板级规则之后**——按下色沿用既有规则，本块只把过渡放慢到 400ms，上移会让颜色在过渡生效前改掉、退化成瞬切。作用域只到挂 `sf-hold` 的两颗按钮，其余 19 颗 `sf-primary` 主按钮的按下反馈不变；文案显隐全由样式控制（XAML 里写死 `IsVisible` 会压过选择器）
- **统计与删除不再反序列化全部快照**：`ISeatingSnapshotRepository` 新增 `CountAsync` / `ListIdsAsync`（只走目录索引，不读快照内容）——快照内嵌整份布局，此前每次进设置页都要解析所有快照文件，浏览器端（IndexedDB + WASM）代价最明显
- **浏览器端类别选择浮层抽公共实现**：`WebDialogService` 的导出/导入与删除两种入口合并为一个泛型方法，`CancellationToken` 现在真正生效（取消时按「取消」收尾并清理浮层，不留悬浮层）；桌面对话框同样在取消时关闭
- **文档**：`docs/presentation/Design_Spec.md` 补充 `Hold` 令牌、「长按按钮按下渐深」动效行与 `sf-hold` 样式类说明（含紧凑/手机档无文案可换的边界）

## [2.5.0] — 2026-12-12

### Added
- **Web 端支持 PWA（可安装 + 离线启动）**：新增 `wwwroot/manifest.webmanifest`（`display: standalone`、相对 `start_url`/`scope`、中英名称与四档图标）与根作用域 `wwwroot/sw.js`。入口文件（`index.html` / `dotnet.js`）走 network-first，带 10 位内容指纹的 `_framework` 资源（含卫星资源、`icudt_*.dat`）走 cache-first，导航断网回退缓存的 `index.html`；首次在线访问后 `main.js` 会把本次实际加载过的资源回填给 SW（SW 只能拦截接管后的请求，`dotnet.js` 与首批运行时资源在注册前就已取回），因此断网也能启动并完整使用（数据本就在 IndexedDB）。版本一致性按版本清单（本项目在 `_framework/dotnet.js`）的 SHA-256 判定，摘要变化在下一次导航开始时清空资源缓存，避免新旧混用与逐版堆积约 18 MB；版本探测会排除 HTML 兜底页（content-type 或首字节判定）与体积异常响应，避免 CDN/SPA 兜底页伪装成清单导致版本信号失真。启动页新增 15s 兜底：模块或运行时资源彻底加载失败时切到错误态，不再永远停在 0%。更新为静默方式（`skipWaiting`，下次启动生效），不打断会话。图标由 `Assets/SF_icon_mini_background.png` 派生（192/512/maskable-512/apple-touch-180）；`index.html` 补充 manifest、明暗 `theme-color`、`apple-*` 与 `mobile-web-app-capable` 元信息。`Program.cs` 通过 `StartBrowserAppAsync` 的 options 显式关闭 Avalonia 自带的 `avalonia-sw.js`（12.2.1 默认即 false；SeatFlow 的保存走 `js/files.js`，不需要它的流式下载回退）

### Changed
- **移除过时的开发辅助文件与任务**：删除根 `CLAUDE.md`（AGENTS.md 已是 AI 指南唯一来源）、`scripts/build/clean.ps1` / `publish.ps1`（只保留 `.sh`，Windows 走 Git Bash/WSL），以及 `dotnet r` 任务链（`dotnet-tools.json` 去掉 `run-script`、`global.json` 去掉 `scripts` 段）——直接 `dotnet build/test/publish` 即可；`AGENTS.md`、`docs/INDEX.md`、`CONTRIBUTING.md`、`README.md` 中指向这些文件的说明同步更新
- **文档与产品文案精简**：README 去掉冗余指引与过期表格行、CONTRIBUTING 删除与 AGENTS.md 重复的 AI 小节；About 页中文描述去掉已移除的「插件扩展」提法（与英文描述对齐）；PWA manifest 名称收紧为「SeatFlow 座流」、描述精简，`index.html` 的 meta description 同步

### Fixed
- **`.seatsets` 导出在 store 模式下重复类别前缀**：归档键被拼成 `Venues/Venues/xxx`、`Assignments/Assignments/xxx`（`CollectFilesFromDirectoryAsync` / `CollectFilesRecursiveAsync` 直接把「存储根相对路径」再拼一次类别前缀），而导入端按归档键原样写入，于是换电脑/新装（空数据目录）导入后，会场、名单、快照与策略运行时配置全部落在嵌套子目录里——界面显示为空，导入报告却仍是「成功 N 个文件」（导回原数据目录时因原文件尚在而看不出问题）。现先剥掉目录前缀再拼类别前缀。**导入端同时兼容存量旧包**：键形如 `Venues/Venues/x`、`Assignments/Assignments/...` 时折叠一层后恢复（2.0.0–2.4.1 导出的备份因此也能正常还原，并会记一条 warning）。补四条回归测试：store 模式导出键名（含快照层级与策略子目录）、导出→导入空目录、旧包折叠、路径模式快照键不扁平化（存量测试只用路径模式构造，故 CI 未发现该缺陷）

## [2.4.1] — 2026-12-05

### Changed
- **画布手势代码拆分**：`SeatingCanvas` 的指针状态机、双指缩放与捕获丢失兜底移到 `SeatingCanvas.Gestures.cs`；阈值判定收敛到 `PointerGesture.ExceedsThreshold`，绘制 / 几何命中 / 布局仍留在主文件（行为不变）
- **依赖升级（累计自 2.4.0）**：Avalonia 12.2.0 → 12.2.1（Desktop / Browser / Themes.Fluent / Fonts.Inter / Headless / Headless.XUnit / Skia；上游修掉触摸/手写笔下 `Tapped` 在 `DoubleTapped` 之后重复触发、Windows 触摸/手写笔拖放不工作、Wayland 触摸事件带尾帧三项与触屏交互直接相关的问题）、Serilog 4.4.1 → 4.4.2、Serilog.Extensions.Logging 11.0.0 → 11.0.1、Serilog.Sinks.File 7.0.0 → 8.0.0（`Fatal` 事件立即刷盘；周期刷盘与 Sink 释放并发时不再抛 `ObjectDisposedException`）、SkiaSharp 与 `SkiaSharp.NativeAssets.Linux` 4.158.0 → 4.159.0（托管与本地资产必须同版本，否则 Linux 上 `SkiaSharpVersion.CheckNativeLibraryCompatible` 崩溃）、xunit.v3 4.0.3 → 4.0.4、xunit.runner.visualstudio 4.0.1 → 4.0.2。`SeatFlow.Presentation.Tests` 继续锁定 xunit.v3 3.2.2（Avalonia.Headless.XUnit 12.2.1 仍按 `xunit.v3.extensibility.core` 3.2.2 编译，4.0.x 会 `MissingMethodException`）；本项目走 Microsoft.Testing.Platform，不受 xunit 4.0.3 起的「结果 JSON 上报可能丢用例」缺陷影响，但仍一并升到修复版
- **依赖盘点结论（其余均为最新，本次未动）**：ReactiveUI.Avalonia 12.1.9（NuGet 上的 `14.7.1` 已 unlisted 且是 Avalonia 11 / ReactiveUI 19 时代的历史包，勿升）、CommunityToolkit.Mvvm 8.4.2、AvaloniaUI.DiagnosticsSupport 2.2.3、EPPlus 8.7.3、QuestPDF 2026.9.2、CsvHelper 34.1.0、Markdig 1.6.0、OpenTelemetry 1.21.0、FluentIcons.Avalonia 2.1.345、System.Linq.Async 7.0.1、Serilog.Enrichers.Thread 4.0.0、Microsoft.Extensions.* 11.0.0、Microsoft.NET.Test.Sdk 18.12.0、NSubstitute 6.2.0、FluentAssertions 8.11.0、Velopack 1.2.161（1.3.x 仍是预发布）、avdt 2.2.3、run-script 0.6.0

### Fixed
- **触摸拖动 8px 阈值失效**：按下点取 Border 坐标、移动点取视图坐标，差值恒含列表项偏移，任何微小抖动都会启动拖拽；两处统一为视图坐标
- **触摸落座判定统一**：幽灵高亮、松手落座、长按共用 `CanPlaceStudentOn`（`IsDisabled/IsFixed/IsOccupied` 全为 false），不再把已占座位高亮为可落座目标
- **长按落座后误入交换模式**：长按放好学生后抬手仍会触发一次座位点击；现落座后抑制下一次点击，并补上画布点击抑制与 VM 落座方法测试
- **捕获丢失回归用例空转**：原先用新建 `Pointer` 实例触发 `PointerCaptureLost`，必然命中「非当前指针」提前返回；现用真实指针验证「仍按下时丢捕获 = 取消本次手势，下一次点击正常」，并修正画布中关于事件顺序的注释
- **触摸/长按落座异常静默**：视图不再直接 fire-and-forget `ExecuteDropAsync`，统一走 VM 的 `SafeExecuteAsync`；系统拖放被外部打断时记录日志后按未发生处理
- **平移边界注释与实现对齐**：实际规则为「至少保留 `min(板面尺寸, 75% 视口)` 可见（板面小于 75% 视口时整块可见）」；保留的 25% 余量用于捏合缩放时保住锚点，文档不再写成「比视口小就整块保留」
- **测试与死代码清理**：移除未使用的 `RawPointerPositionForTest` / `LastPointerPositionForTest` / `TouchDragStudentNameForTest` / `TouchDragActiveForTest` / `_touchDragBorder` / `HitTestSeatAt`；测试改用 `ContentOffsetForTest` 与 `BoardMargin`，去掉 `Thread.Sleep` 轮询与重复的双指手势样板

## [2.4.0] — 2026-11-29

### Added
- **工作台空态提示轮换显示**：内容改由嵌入资源 `Data/tips.json` 定义（单数组 + 内联 i18n，支持 FluentUI 图标与 `{appVersion}` / `{time}` 占位符），每 8 秒顺序轮换一条、进入页面随机起点、指针停留暂停、离开页面或生成座位安排后停表；切换时 120ms 淡入淡出。数据缺失时回退到原「长按连续生成」文案。未知占位符与无法识别的图标名按「原样保留 / 只丢图标」处理，不吞内容。提示扩充到 14 条（新增未分配点选入座、`Ctrl+Z`/`Ctrl+Y` 与「记录」页签、画布方向键 + `Enter`、导出「教师视角」行列反转、`.seatsets` 拖入整包恢复、快照每会场保留 30 份、策略警告汇总等），英文文案压到 54–63 字符避免 360px 窄屏截断
- **从工作台导出的 xlsx 恢复工作区**：导出产物新增隐藏工作表 `seatflow`（magic + 分块 `base64(gzip(payload))`），内含会场、名单（含学生 ID）与「格子 → 座位」映射；工作台命令栏新增「导入结果」（保存左侧，手机档收进 `⋯`，并支持把 `.xlsx` 拖入工作台）。点击后先提示「仅支持 SeatFlow 导出的座位结果」，再三选：**临时修改**（仅内存，不写任何文件）/ **导入数据**（补写缺失的会场与名单、写一条快照）/ **取消**
- 导入以**表格可见文本**为准：在 Excel 里改名/换人后导回同样生效；名单内重名用单元格零宽标记消歧，无法分辨者留空并汇总告警；表格结构被改动（插删行列、改表名）时拒绝导入
- 会场**永不覆盖**：本机缺失才写入、哈希一致跳过、内容不同只告警；名单内容不同则另存副本（名称后缀 `(导入)`）
- 第 2 行信息行新增批注：建议在 SeatFlow 内微调后再导出；改座位请剪切单元格而非删除重打
- **触屏长按落座**：画布长按（`Gestures.Holding`）把当前选中的未分配学生放入长按命中的空座，作为触摸设备上比拖拽更稳的替代手势

### Changed
- **导出产物结构调整**：Excel 布局导出不再单独写 `Metadata` 工作表，元数据并入隐藏恢复表；`Seating` 表结构与打印设置不变
- **快照会场来源改为当前内存布局**：`CreateSnapshotAsync` 的 `venueFile`/`venueHash` 由 `_currentLayout` 序列化生成（此前读仓储原文），使临时导入态、离开拦截保存、回滚前自动备份三条入口都能写出自包含快照
- **哈希算法收敛**：会场/名单的内容哈希与序列化口径集中到 `ContentHashHelper`，导出端与落盘端共用同一实现
- **依赖升级（累计自 2.3.1）**：Avalonia 12.1.4 → 12.2.0（含 Desktop / Browser / Themes.Fluent / Fonts.Inter / Headless / Headless.XUnit / Skia）、ReactiveUI.Avalonia 12.1.6 → 12.1.9（依赖 ReactiveUI 28 / ReactiveUI.Binding 12.1）、SkiaSharp 与 `SkiaSharp.NativeAssets.Linux` 4.154.0 → 4.158.0、Microsoft.Extensions 10.0.14 → 11.0.0（含 `System.Security.Cryptography.Xml`）、Serilog 4.4.0 → 4.4.1、Serilog.Extensions.Logging 10.0.0 → 11.0.0、CsvHelper 34.0.0 → 34.1.0、EPPlus 8.7.2 → 8.7.3、OpenTelemetry 1.20.1 → 1.21.0、Markdig 1.5.1 → 1.6.0、QuestPDF 2026.9.1 → 2026.9.2、Microsoft.NET.Test.Sdk 18.11.0 → 18.12.0、xunit.v3 4.0.2 → 4.0.3（`Presentation.Tests` 继续锁定 3.2.2，Avalonia.Headless.XUnit 12.2.0 仍按 3.2.2 编译）；`vpk` / `Velopack` 1.2.161 已是最新稳定版，`avdt` 2.2.3 与 `run-script` 0.6.0 同为最新
- **ReactiveUI 28 的命名空间改为显式声明**：ReactiveUI 27+ 只在 `ImplicitUsings=enable` 时自动导入 `ReactiveUI.Binding` / `ReactiveUI.Binding.ObservableForProperty`，本项目显式管理 using，故在 `SeatFlow.Presentation.Avalonia.csproj` 中用 `<Using>` 声明这两个命名空间（对应 dependabot #88 的构建失败修复）

### Fixed
- **触屏拖动选人假死**：在触摸屏 / 手写笔设备上，从「未分配」列表拖动学生时列表卡在拖拽态、整页失去响应。根因是触摸路径也 `await DragDrop.DoDragDropAsync`——触摸指针仍被捕获，`DragOver`/`Drop` 不触发、`await` 永不返回。触摸/手写笔改走「选中 + 视图根捕获指针自己跟踪」：移动超过 8px 启动拖拽、画布显示幽灵姓名胶囊与目标高亮、松手命中空座落座，`PointerCaptureLost` 兜底清理；鼠标仍走系统 DnD 并补了异常兜底
- **触屏画布手势全失效**：`SeatingCanvas` 用 `IsLeftButtonPressed` 判定响应，触摸/手写笔恒为 `false`，点座位、拖座位、空白平移全部被直接 return。现按 `PointerType.Touch/Pen` 放行，单指状态机改为按指针身份跟踪，新增 `OnPointerCaptureLost` 与 `ResetPointerState()`，捕获丢失后不再停滞在拖拽态
- **双指缩放抽搐 / 比例对不上手指**：两根手指共用一个位置字段，第一根手指一动就覆盖第二根，间距瞬间归零、缩放先掉到 `MinZoom` 再弹回；增量百分比累加还让误差逐帧放大。现两指各记各的位置，缩放改为绝对值映射 `clamp(起点缩放 × 当前间距 / 起点间距, MinZoom, MaxZoom)`，捏合优先接管单指拖拽
- **会场可被拖出视口**：`PanOffset` 原先无边界，能把会场无限推出可见区域，跨「居中 ↔ 贴边」时还会跳变。现统一经 `ClampPan`（每个方向至少保留 75% 视口可见，会场小于视口时整块保留），并新增 `ResetView` 供缩放百分比按钮一键回到初始视图
- **文件写入原子化**：会场 / 名单 / 快照写入改为「同目录临时文件 → `File.Move(overwrite: true)` 覆盖」，失败时清理临时文件、目标文件保持原样，避免进程中断留下半截 JSON 阻断后续读取

## [2.3.1] — 2026-11-15

### Added
- **更新检查失败可「不再提醒」**：启动自动检查发现更新服务不可达时，弹窗新增「不再提醒」按钮，选择后写入 `AppSettings.SuppressUpdateFailedNotice`，后续启动不再提示前往 GitHub Releases 手动下载；检查本身照旧执行。设置页「更新」卡片新增同名开关可随时恢复，设置页手动检查失败仍会提示
- **在线版启动计数**：WASM 运行时资源加载成功后向官网 API 上报一次下载计数（`downloads` 计数器），与官网下载页共用统计；本地 loopback 环境不上报
- **CodeQL advanced setup**：新增 `.github/workflows/codeql.yml` 取代 GitHub 托管 default setup——仅扫描 C#（`build-mode: manual` 构建桌面壳，避开 wasm-tools）、`trap-caching: false`，只在改动 `src/**` 等的 PR 与每周一 03:00 UTC 运行

### Changed
- **客户端 API 基址迁到 `api.seatflow.work`**：遥测、排座计数、版本更新说明与在线版启动计数统一由 `SeatFlow.Core.SeatFlowEndpoints` 提供，不再依赖 apex 的 `/api/*` Worker 反代（该反代保留到旧版本用户减少）；新增 `AppSettings` 1.0 → 1.1 → 1.2 迁移链，只把仍是旧默认值的 `Telemetry.ServerUrl` 改写为新域名，用户自定义地址保留
- **AppSettings 迁移链修复**：磁盘上的 `AppSettings.json` 是 PascalCase，而版本读取是大小写敏感的，导致迁移一直在 1.0 处断裂；现版本号/键名查找兼容两种大小写，并把迁移器清单收敛到 `AppSettingsJsonMigration`——遥测管线的早期配置读取（ServiceProvider 建好之前那条路）也走同一套迁移，否则升级后仍会把遥测打到旧域名
- 开发工具：avdt（Avalonia DevTools）2.2.1 → 2.2.3，与 Avalonia 12.1.4 配套

### Fixed
- **CI 改用不依赖缓存的流水线**：移除 `release.yml` 的 `publish/history`（Velopack 打包历史）与 `publish-web.yml` 的 `~/.nuget/packages` 缓存——前者保留全部历史 delta + 最新 2 个 full 的 nupkg × 4 RID（估算 0.8–1.6GB）且 key 含 `github.run_id`，`actions/cache` 对已存在的 key 不覆盖，条目只增不减；后者单条目即数百 MB～1GB。现稳定版打包历史每次由 `sync_velopack_history.py` 从 OSS 全量回填，WASM 发布直接 restore，依赖与产物均在运行时重新获取
- **CodeQL 缓存按提交累积**：default setup 每次 push/PR 为每个语言（csharp/javascript/python）新建一条 `codeql-overlay-base-database-*` 缓存（key 含 commit sha，永不覆盖，约 43.7MB/次），条目随提交线性累积；改用 advanced setup（仅 C#、`build-mode: manual`、`trap-caching: false`）后不再写入该类缓存——`manual` 下 action 会回退 full database，overlay 与 TRAP 缓存均不写入；已清理存量 15 条（218MB）
- **构建产物长期占用 Actions storage**：`release.yml` 的 `upload-artifact` 此前未设 `retention-days`，4 个 RID × 130–190MB 的安装包默认保留 90 天，是 Actions storage 的主要占用（清理前 30 个 / 3884.5MB）；现设 `retention-days: 3`（产物只服务于「构建 → `publish.yml` 发版」这段分钟级窗口），并已删除历史产物（剩余 4 个 SARIF artifact，0.25MB）

## [2.3.0] — 2026-10-18

### Added
- **OOBE 首次设置重写（ADR-016）**：移除 CodeWF Guide 与 JSON Tour，改为 `MainView` 内全屏覆盖层；欢迎/遥测 → 启动偏好 → 名单 → 会场 → 生成交接，真实写入数据集与会场
- 首启判定 `FirstLaunchPolicy` + `StartupRestoreState`：真实首启、设置重跑、`.seatsets` 自动导入均进入 OOBE；`IsFirstLaunch` 在首启落盘、完成/跳过/首次生成成功才置 false
- 自绘 `CoachMarkOverlay`：高亮生成按钮，成功/失败/缺数据卡片；全屏 OOBE 与交接阶段统一 `IOobeService.IsActive`
- `VenueGridPreviewBuilder` / `SeatLayoutSnapshotNormalizer`：OOBE 与会场页共用网格预览几何
- 遥测 `ApplyEnabled`：OOBE 单次写盘后同步内存状态，避免 `SetEnabled` 二次落盘竞态

### Fixed
- **快照预览与工作台/会场页一致**：快照 Grid 预览改用 `GridVisualGeometryBuilder` 的统一视觉几何（同桌 0.8 压缩、坐标放大、40px 内边距），讲台居中且圆形渲染、门保持固定尺寸；会场页加载缺失/零值间距时回退到 `VenueLayoutDefaults`（60/45、40/32、讲台 100×40），避免与会场页/OOBE 预设漂移
- **Web 端文件拖放导入**：浏览器外壳此前未挂载 `FileDropHandler`，且拖入文件只有浏览器句柄；现挂载全局拖放并把文件写入 MEMFS 临时路径，人员/会场/设置/排座页的 `.xlsx`/`.csv`/`.json`/`.seatsets` 拖入导入恢复可用
- **Web 端关闭未保存提示**：新增 `sf.lifecycle` 与 `WebUnsavedChangesGuard`，关闭/刷新标签页时按当前页面 `IsDirty` 触发浏览器确认

### Changed
- **OOBE 界面统一**：欢迎屏改为「第一排」三步课桌布局（中间过道），移除右侧装饰预览卡、重复的「跳过设置」与左上角占位 S 徽标；名单表格抽为共享 `StudentRosterTable`，与人员管理页共用行内编辑/新增行，已有数据集可编辑并原地更新（保留导入顺序）；会场步骤复用会场页的 `sf-chip` 过道、`sf-field`/`sf-hint` 标签与范围/tooltip，会场预览改为编辑区下方的全宽卡片，支持拖空白平移与滚轮缩放
- **OOBE 新建会场与会场页统一**：默认参数收敛到 `VenueLayoutDefaults`（60/45、40/32、过道 60、讲台 100×40），新建 ID 改为 8 位并使用 `新会场_<id>` 命名，修复同行列/过道下布局不一致与长 ID 不符合规范的问题；会场步骤不再自动选中上次会场，默认创建新会场
- 首次启动不再弹独立遥测同意对话框；遥测实际启用条件为 `Enabled && ConsentShown`
- 自动更新检查延后到 OOBE 完成后；OOBE 活跃期间快捷键与文件拖放短路
- 已有网格会场在 OOBE 中只改四项并保留其他元数据/座位 ID；非网格会场只读沿用
- OOBE 健壮性：跳过设置按关闭处理遥测；保存期间锁定步骤表单并校验会场编辑版本；首启判定在环境警告写盘前采样；生成缺数据精确区分会场/名单并支持空名单返回补全
- **会场基础参数**：Grid 新建默认横/纵间距调整为 60/45；基础参数第一行移除原点 X/Y（默认值仍为 200/200，已有会场保留原值）
- **排座工作台数据选择与会场侧栏统一**：左侧数据列表改为顶部常驻的「会场 / 名单」折叠下拉（含手动刷新），空态欢迎卡中部同时保留同一组下拉；每次进入页面自动刷新两个列表并保留选中项，释放画布空间。会场与布局页左侧列表改为与人员/策略页一致的平铺侧栏（`SfSurface2Brush` + 分隔线 + `ListBox.sf-select`），列表项展示名称、座位数与布局类型，不再使用悬浮卡片
- `version.py` 移除 onboarding 配置版本跟踪；移除 HTML 样机与截图基准，视觉规范统一到 `Design_Spec.md`
- 依赖升级：Avalonia 12.1.4、Microsoft.Extensions 10.0.13、EPPlus 8.7.2、OpenTelemetry 1.20.0、Markdig 1.4.1、FluentIcons.Avalonia 2.1.344、Microsoft.NET.Test.Sdk 18.11.0；除 `Presentation.Tests` 继续锁定 xunit.v3 3.2.2 外，其余测试项目升至 4.0.2

### Removed
- `CodeWF.AvaloniaControls`、`Guide` 控件/主题、`PhaseGuideIndicator`、`onboarding_config.json`、`OnboardingService`、`IGuideSeedTarget` 及旧引导资源/测试

## [2.2.0] — 2026-10-11

### Added
- **4 条新内置策略（总数 11 条）**：`HeightPriorityStrategy`（60，独立，矮个优先前排）、`SnakeOrderStrategy`（10，独立，确定性填充）、`GenderDeskMateStrategy`（44，依赖，默认男女搭配可切同性同桌）、`NoDeskMateStrategy`（42，依赖，搭配组内任意两人不互为同桌）
- 蛇形顺序策略参数：排序规则（名单顺序/姓名自然序/身高/性别）+ 升降序 + 起始方向，可关闭蛇形走向
- 声明式 `Dropdown` 参数控件落地（`dropdownValues` + `dropdownLabels` 内联 i18n，持久化稳定标识；`GetParamString`/枚举解析）
- 学生选择器多选能力：codeBlock `studentPickerMultiSelect`（一行一个搭配组，成员存 `Values["members"]`；组内自动去重、跨组并集、删除学生自动清理）
- **响应式三档布局（ADR-015）**：`LayoutTier`（Desktop >900 / Compact 600–900 / Phone ≤600）取代单一 900px 紧凑断点；桌面窗口最小尺寸 550×600 → 360×480，可缩至手机比例
- **手机档壳层导航**：底部 Tab 栏（排座 / 人员 / 会场 / 策略 / 更多），禁用页在 Tab 与「更多」菜单中隐藏；手机档取消外壳顶栏，页面命令栏自带标题
- **手机档页面面板全屏覆盖**：`SideDrawerState` 三态升级（桌面内联 / 紧凑右抽屉 / 手机全屏 + 返回头部）；排座工作台左选择栏与右检查器同步三态化
- **命令栏三档行为**：桌面全文字；紧凑档图标化（混合按钮收紧为 30px 图标）并 WrapPanel 换行兜底；手机档「标题 + 高频图标 + ⋯ 溢出菜单」（导出/批量删除/保存等低频动作入菜单）
- **对话框尺寸钳制**：`DialogSizing` 按宿主窗口（桌面）或视口（Web overlay）钳制宽高，内容超高可滚动；`sf-modal` 最小宽 420 → 280
- **排座工作台「长按连续生成」**：按住生成按钮 ≥400ms 进入连续生成会话（结果应用后间隔 250ms 再次生成），松开（任意位置）/ 指针捕获丢失 / 离开页面即停（在途那次跑完再退出）；会话内排座计数只 +1、抑制逐策略进度消息、已有结果时画布不闪现欢迎卡；短按行为不变
- **窄屏显性会场/数据集选择**：排座工作台窄屏下空态在欢迎卡内、生成态在命令栏下方提供下拉菜单（含占位提示），不再只藏在「数据」图标抽屉中
- **在线版启动加载页**：加载页显示「正在下载应用资源 x/y（%）」进度条与首次加载体量提示，启动失败提示刷新重试；进度由 .NET WASM 运行时 `onDownloadResourceProgress` 上报（中英双语、明暗主题自适应）
- 日志启动自述 `StartupBanner`：每次启动首条日志记录版本/标签/提交/构建日期/.NET/OS/架构/数据目录/启动时刻（桌面写文件、浏览器写 Console）
- 快照详情新增「人员数据集」字段，会场/数据集以「名称（id）」显示（旧快照优雅回退）
- 响应式测试：`ShellLayoutTierTests`（断点解析/外壳档位可见性/面板三态/命令栏不溢出）、手机尺寸视觉基线（360×640 / 390×844）

### Fixed
- **引导目标自适应展开**：引导步骤打开时自动展开侧栏（桌面）/ 导航抽屉（紧凑档）与页面列表面板（排座选择栏、策略·快照·会场列表），其余步骤先收起浮层；目标仍不可见时回退居中卡片——修复非完全展开模式下引导高亮框落在折叠/隐藏区域的问题

### Changed
- `RosterFile` 落盘保留导入顺序（`StudentsHash` 仍按 Id 排序计算，顺序无关），支撑「名单顺序」排座
- `NaturalStringComparer` 从 Presentation 下移至 Core，供策略层复用
- **会场与布局页补齐窄屏适配（最后一个）**：列表转抽屉/全屏覆盖，字段 WrapPanel 流式换行，门坐标行与禁用座位/Freeform 工具行可换行，命令栏图标化
- 人员名单表格手机档改为最小宽 480 + 横向滚动（保持各编辑列可用）
- 历史快照会场选择器宽度随档位收缩（手机档 140px），批量删除收进 ⋯ 菜单
- 策略配置块编辑器标题行与行模板改 WrapPanel（窄屏自动换行）
- 引导卡片在手机档改为底部定位
- Headless 测试基建注册 Inter 字体（`WithInterFont()`），MainView 级布局测试可用
- 在线版发布流水线移除冒烟测试（Cloudflare 反爬对 GitHub Runner 返回 403，无法自证且空转超时），部署验证改依赖上传完整性校验与 KV 写入结果；产物校验新增 `.br` 预压缩存在性检查（约 47MB → 约 18MB 首屏体积）；回滚提示保留

## [2.1.0] — 2026-10-02

### Added
- **UI 彻底重构（M0–M6，ADR-014）**：方向 B「方格纸」令牌体系（`Resources/Tokens/`，颜色/间距/圆角/字阶全令牌化，明暗双主题）、自绘 `SeatingCanvas`（Grid/Polar/Freeform 统一几何命中、拖拽交换、Ctrl+滚轮缩放/空白平移、方向键虚拟焦点）、新信息架构（7 页：Home 移除、自由点管理并入会场与布局、排座工作台三栏 + 右栏页签、侧栏分组、≤900px 左右抽屉）
- 页面生命周期与横切服务：`IPageLifecycle`（`OnEnterAsync`/`OnLeaveAsync`/`InitializationTask`）、`DirtyTracker`、`IDialogGate`、`IBusyScope`、`IShellLayoutService`、`IGuideSeedTarget`；`ViewLocator` 按 VM 弱引用缓存视图
- 引入 ReactiveUI.Avalonia 12.1.5 与 CommunityToolkit.Mvvm 双范式共存（ADR-014；Avalonia 升级至 12.1.3）；全量编译绑定（`ReflectionBinding` 实际使用 0）
- 主题色可调（默认 `#83B6DE` / 跟随系统）；画布右下角缩放控制条；座位姓名自动换行（最多两行）；快照预览按坐标等比放大到可读尺寸
- 新增 Headless UI 测试项目 `tests/SeatFlow.Presentation.Tests`（Avalonia.Headless.XUnit + Avalonia.Skia 真实绘制 + 视觉基线/像素回归）；无头 UI 采样工具链迁至 `scripts/ui-inspect/`
- 新增 `docs/UI_REFACTOR.md`（重构记录）与 `docs/adr/ADR-014`；`AGENTS.md` 取代 CLAUDE.md 成为 AI 指南唯一来源

### Changed
- 会场与布局：Grid/Polar/Freeform 并入单页；参数变更 120ms 去抖 + 增量更新（INP 315ms → 18ms）；保存时按位置复用座位 ID
- 名单页行「显示/编辑」轻量切换 + 按规模自适应虚拟化；策略页缓存复用；快照页 Transient → Singleton + 显式刷新 + 自绘画布预览
- 设置页改分组卡片两列网格（紧凑单列）；关于页核心依赖清单更新；欢迎卡改紧凑展开条
- 引导系统接口化：演示数据注入下沉到页面（`IGuideSeedTarget`），移除静态状态，步骤语义与覆盖不变
- 页面切换去除 200ms 淡出 + 100ms 间隔，改为即时切换
- 默认桌间距统一为 32；过道宽度项左对齐；侧栏品牌区「SeatFlow」水平垂直居中
- 移除死依赖 `Svg.Controls.Skia.Avalonia`（顺带修复 Linux 桌面 Skia native 版本错配），桌面显式对齐 `SkiaSharp.NativeAssets.Linux 4.153.1`
- **座位安排导出全面重设计**：统一页眉信息（「座位表 + 短时间」标题、会场/名单/视角/完整生成时间、By SeatFlow 版本小字）与导出文案（随 UI 语言注入 `ExportOptions`）
- XLSX/CSV 采用正式打印风：标题/信息行合并、自适应列宽与行高、细线框、低饱和浅色块、讲台居中合并、门用虚线边列；XLSX 关闭网格线、冻结表头、横向适应一页宽并重复打印标题行
- PNG/PDF 采用应用预览风：圆角座位卡、讲台居中宽块、过道留白、门虚线圆角牌、图例化配色；PDF 改为内容自适应页面并居中排版，不再出现大片空白；PNG 限制长边 ≤ 2000px 并回退嵌入 Noto Sans SC，保证无中文字体环境也能正确渲染
- **发布流水线增量更新修复**：稳定版构建以 OSS 为唯一真源同步 Velopack 打包历史（`sync_velopack_history.py`，全部 delta + 最新 2 个 full，双向对账）并跨运行缓存 `publish/history`，`releases.{rid}.json` 携带完整 delta 链；修复此前 `fetch_previous` 因 Worker 403 静默失败导致从未生成 delta 的问题；CI vpk 钉 1.2.161；移除 NuGet 缓存

### Fixed
- WASM 运行时语言切换（此前 en-US 永远回退中文）：`UseSystemResourceKeys=false` + `main.js` 预加载卫星资源
- 主题色按钮悬停文字变黑/背景变灰：Fluent 按钮模板级前景与背景覆盖（含像素回归测试）
- 选择列表选中底色失效：模板部件选择器修正（`Border#PART_BackgroundBorder` → `ContentPresenter#PART_ContentPresenter`），统一为 `SfListSelectedColor`（浅 `#90A8C0` / 深 `#3E5872`）
- 快照列表恒为空（存储键与会场 ID 不一致）、回滚后画布空白（工作区座位深拷贝）、生成后离开再进入画布残缺
- 快照预览座位重叠/不可读；拖拽座位时其余姓名消失（手势期 LOD 仅大布局启用）；设置页卡片等高空白（UniformGrid → WrapPanel）
- 会场首屏懒加载：仅列 ID，选中/恢复时加载布局并回填名称（消除启动期全量反序列化）
- 浏览器端（在线版）文件导入/导出修复：导入选择器原为空实现，现把所选文件写入内存文件系统临时路径后复用既有管线；成员 CSV、会场 CSV 模板、设置 `.seatsets` 导出补齐浏览器下载；`.seatsets` 类别选择在 Web 以 overlay 呈现（桌面/Web 共用同一 UI 与 ViewModel）
- CSV/XLSX 导入：表头后没有说明/单位行时不再吞掉第一条数据（仅当第二行确为注释行时才跳过，桌面与 Web 行为一致）
- 浏览器文件选择器：选择元素保留至选择/取消再移除，并处理 cancel 与读取异常（避免不弹选择框或 Promise 悬挂）；下载桥接函数改为 async（JSImport 返回 Task 要求返回 Promise，此前导出触发 NRE）
- 在线版发布链路：上传跳过 `.map.br`、完整性校验容忍旧指纹对象、Worker 密钥轮换 API 与冒烟容错
- **导出中门的位置错误**：门不再作为 `[门](x,y)` 文本行输出，改为按几何坐标落入「最近座位行 + 左/右侧边列」，学生/教师视角翻转时门随行列镜像同步换侧；修复 PNG 座位行跳行与过道列宽失效
- 人员管理：修复内置导入模板报「模板缺失」（资源 URI 误用宿主程序集名，改为按模板所在程序集解析）；表格改为按姓名自然排序（汉字按拼音、数字按大小，同名按 Id 兜底），不再直接显示仓储按 GUID 规范化的顺序

### Removed
- `Behaviors/CanvasZoomPan`、`Behaviors/ZoomOnScroll`（矩阵变换并入 `SeatingCanvas`）
- `HomeView/HomeViewModel`、`FreeformManagementView/FreeformManagementViewModel`、`MainWindowViewModel` 及 107 个无引用 i18n 键
- 静态可变状态：`ViewModelBase.Dialog`、`KeyboardShortcutHandler.ShortcutConfig`、`FileDropHandler._host`、引导静态缓存（全部改为构造注入/DI）

## [2.0.0] — 2026-09-19

### Added
- **在线版（Web/WASM）正式部署**：`publish-web.yml` 在桌面正式版发布成功后自动构建 WASM 并发布到 `https://online.seatflow.work`（OSS 版本化目录 `online_worktable/<version>/` + Cloudflare KV 原子切换 + `.br` 协商回源；预发布/手动发布不进入流水线）
- `scripts/ci/upload_web_oss.py`：上传与完整性校验、KV 切换、秒级回滚（`--switch-only`）、旧版本清理（保留最近 5 个，current 永不删除）
- **Web/WASM 浏览器支持（双壳架构）**：`SeatFlow.Presentation.Avalonia` 转为共享类库（`net10.0;net10.0-browser`），启动逻辑拆分为 `SeatFlow.Desktop`（桌面 EXE）与 `SeatFlow.Browser`（WASM 静态站）；存储经 `ILocalDataStore` 抽象（桌面=文件系统 / Web=IndexedDB）
- 浏览器端文件互操作（`interop.js` / `files.js`）：IndexedDB 数据桥接、文件选择与 Blob 下载，CSV/XLSX/JSON 导入导出与 `.seatsets` 打包在 Web 端等价可用
- Web 端 CJK 字体回退（Noto Sans SC，SIL OFL 1.1）、DevTools Console 日志、语言预加载、模态对话框 overlay 化

### Changed
- `IFileService` 字节化与 `IUrlOpener` 抽象；PDF/图片导出、自动更新、Watchdog、单实例等桌面专属能力在 Web 端隐藏
- 新增 `net10.0-browser` 目标的 SkiaSharp 链接顺序 workaround（dotnet/runtime#109289）

### Removed
- **移除插件系统（ADR-013）**：删除 `SeatFlow.Contracts`、`SeatFlow.Plugins.Sdk`、`SeatFlow.Plugin.TestFixture` 项目与 `src/plugin-examples/`，并移除 `NLua`、`Microsoft.CodeAnalysis.CSharp.Scripting` 两个 NuGet 依赖
- 删除插件运行时（`PluginManager`、`PluginLoadContext`、包清单与配置服务）与 Lua/C# 脚本策略（`Application/Scripting/`）
- 删除能力系统（`Capability.cs`、`IFixedSeatCapability`、`TryMarkFixed` 能力校验），`FixedSeatStrategy` 直接设置 `Seat.IsFixed`
- 删除插件管理页（`PageKey.PluginManagement`）、相关 i18n 键与 `onboarding_config.json` 页面引导
- 删除插件系统文档：`docs/sdk/`、ADR-007、ADR-012；ADR-003 修订为纯分层架构；ADR-013 记录本决策

### Fixed
- `rotate_worker_secrets.py` 下发密钥名修正为 `OSS_ACCESS_KEY_ID` / `OSS_ACCESS_KEY_SECRET`（与 Worker 读取绑定一致），并支持一次轮换 `oss-proxy,online_worktable` 两个脚本；`release.py` 本地轮换同步支持多脚本与共用密钥回退

## [1.4.1] — 2026-07-24

### Added
- **导入表格智能字段识别**：CSV/XLSX 导入不再要求严格模板格式，系统自动扫描单元格寻找已知字段名，按命中位置推测列式/行式布局并读取数据。支持字段不在第一行、双列名单聚合、合并单元格、2-连续空终止等场景
- **字段映射 JSON 数据驱动**：`Data/field_mappings.json` 嵌入式资源替代硬编码 `ColumnMap`，扩展标签覆盖（"名字""学生姓名""身高(cm)""前排需求"等变体），JSON 与回退映射双保险
- **导入失败帮助按钮**：导入数据为空时弹窗新增"查看帮助"按钮，点击直接跳转在线文档对应章节
- **扫描失败排查文档**：用户文档新增折叠排查章节，覆盖双空阻断、字段未识别、行列交织、合并格丢失、双列不齐等常见问题

### Changed
- `StudentDataMapping` 从硬编码字典改为嵌入式 JSON 资源懒加载，新增版本校验
- `IApplicationFacade` 新增 `GetDataSourceDimensionsAsync` 方法，导入前检测数据范围
- 导入范围超过 70×70 时弹出范围确认对话框

### Fixed
- CSV 导入空白行被 `IgnoreBlankLines` 丢弃导致行号偏移——添加 `FullReadConfig` 保留空白行
- 不对称双列名单（`|姓名|性别|姓名|需要前排|`）分组错误——`ComputeColumnGroups` 改为按列空间位置（锚点边界）分配组，替代原有按列表索引分配

## [1.4.0] — 2026-07-24

### Added
- **Velopack 安装与自动更新**：引入 Velopack 安装框架，支持跨平台安装包（Windows Setup.exe、Linux AppImage，macOS 计划中暂无安装包）和增量自动更新。双源架构（API 网关 `seatflow.work` → GitHub Releases 兜底），已下载的更新包在启动时自动应用
- **遥测系统**：OpenTelemetry 遥测（页面浏览、操作事件、性能指标），opt-in 同意弹窗，支持 Gzip 压缩批量上报
- **日志系统重构**：Serilog 结构化日志替代 `Debug.WriteLine`，实例隔离文件名（`SeatFlow_{yyyyMMdd-HHmmss}.log`），分模块等级覆盖，文件尺寸/数量上限控制（`docs/LOGGING.md`）
- **.seatsets 数据打包格式**：将 AppData 全量数据打包为单个 `.seatsets` JSON 归档（分块 SHA256 校验 + 版本号系统），三种导入途径（设置页面按钮 / 双击文件 / 首次启动自动发现），Win32 命名管道多实例转发
- **文件关联**：Windows `.seatsets` 文件注册到 HKCU，双击自动启动程序导入
- **"仅更新人员数据集"**：不重新排座，仅用最新学生数据更新已有快照
- **安装时数据迁移**：Velopack `--veloapp-install` hook 自动复制安装程序目录下的 `.seatsets` 到应用根目录，首次启动自动导入
- **键盘快捷键系统**：全局快捷键支持（Ctrl+Z 撤销、Ctrl+Y 重做、Ctrl+S 保存、Ctrl+滚轮 缩放、Delete 删除、Esc 取消），采用 Static Behavior + Tunnel 路由实现，与 TextBox 内置快捷键自动避让
- **快捷键设置页面**：在设置中添加"键盘快捷键"卡片，6 个独立 ToggleSwitch 开关，保存后即时生效无需重启
- **初次引导新增快捷键环节**：启动引导（v3.4）新增 Settings 阶段（3 步），引导新用户了解快捷键开关功能
- **引导指示器按阶段呈现**：左下角步骤点从 ~24 个缩减为 9 个阶段点，通过延迟 Dispatch 覆盖 Guide Indicator 实现

### Changed
- **取消单文件发布**：移除 `PublishSingleFile`，改为标准 `dotnet publish` 文件夹输出 + zip/tar.gz 打包。Velopack 安装包作为主要分发形式，便携包保留
- **数据存储路径标准化**：从 `{exeDir}/AppData/` 迁移到 OS 标准路径（Windows `%APPDATA%\SeatFlow\`、Linux `~/.local/share/SeatFlow/`、macOS `~/Library/Application Support/SeatFlow/`）
- **发布文件名简化**：zip/tar.gz 发布文件名从 `SeatFlow-{ver}-{label}-{rid}.{ext}` 简化为 `SeatFlow-{ver}-{platform}.{ext}`
- **日志系统**：`Debug.WriteLine` → Serilog + `Microsoft.Extensions.Logging.ILogger<T>`，`docs/LOGGING.md` 完整文档
- **辅助脚本**：`version.py` 统一管理 App/文件格式/策略清单/引导配置版本；`i18n.py` .resx 资源 CRUD + Designer.cs 自动生成
- **ZoomOnScroll**：滚轮缩放改为 Ctrl+滚轮（不再任意滚轮缩放），普通滚轮恢复 ScrollViewer 正常滚动

### Removed
- **启动时目录清洁检查**（`CheckCleanDirectory`）：不再要求 exe 居于空目录，适配安装包目录结构
- **单文件发布标志**：`PublishSingleFile`、`IncludeNativeLibrariesForSelfExtract`、`IncludeAllContentForSelfExtract`

### Fixed
- **单文件发布数据目录 BUG**：修复 `AppContext.BaseDirectory` 在单文件发布时指向临时解压目录（`%TEMP%\.net\...`），改用 `Environment.ProcessPath`，防止 AppData 在更新/重启后丢失
- **引导系统**：修复引导不显示、死锁、竞态、窗口状态不同步、初次启动配置文件缺失等多项问题
- **UI**：弹窗内容重叠修复、颜色随主题、导入后自动刷新、教师视角导出列镜像修正、修复导出按钮无反应
- **遥测与引导冲突**：修复引导在初次启动时覆盖遥测同意弹窗
- **文件拖放导入**：支持从 OS 文件管理器直接拖入文件到应用窗口完成导入，拖入时显示遮罩覆盖层（支持/不支持两种视觉反馈）。人员管理页支持 `.csv`/`.xlsx`/`.json`，自由点管理支持 `.csv`/`.json`，首页和设置页支持 `.seatsets`，其他页面显示不支持提示

### Added
- **应用数据打包（.seatsets）**：将 AppData 全部数据（设置、会场、名单、快照、策略配置）打包为单个 `.seatsets` JSON 归档文件，支持分块 SHA256 完整性校验和版本号系统
- **三种导入途径**：(1) 设置页面按钮导入/导出，含类别选择对话框；(2) 双击 `.seatsets` 文件自动启动程序导入（需 OS 文件关联）；(3) 首次启动时自动发现 exe 目录下的 `.seatsets` 文件并静默全量导入
- **导入/导出选择对话框**（`SeatSetsSelectionWindow`）：含五个数据类别的复选框、全选/取消全选，区分导出/导入模式
- **文件校验**：导入前校验文件大小（上限 200 MB）、JSON 格式、chunk 哈希和归档哈希，篡改检测
- **尽力而为导入**：单文件/单 chunk 失败不中断整体，返回详细成功/跳过/失败计数
- **i18n**：新增 25 个 `SeatSets_*` 资源键（中/英）
- **单元测试**：11 个 `SeatSetsServiceTests`（往返、篡改检测、部分选择、空目录、超大文件、探测类别等）
- `docs/SEATSETS_FORMAT.md` — .seatsets 文件格式规范文档

### Changed
- `CheckCleanDirectory()` 允许 `.seatsets` 文件存在于 exe 目录（用于自动发现）
- `CheckSeatSetsAutoImportAsync()` 在 AppData 创建前执行，确保数据在引导系统之前可用
- `SettingsView.axaml` 新增"数据管理"区域（导出/导入按钮）
- `IApplicationFacade` 扩展：5 个 SeatSets 方法（Export/Import/Validate/Discover/ProbeCategories）
- `file_versions.json` 新增 `"seatsets": "1.0"` 条目
- `ServiceCollectionExtensions` 注册 `ISeatSetsService`、`SeatSetsSelectionViewModel`、`SeatSetsMigrator`

## [1.2.0] — 2026-06-19

### Added
- **交互式引导系统**：19 步启动引导 + 2 个页面引导（FreeformManagement、PluginManagement），JSON 驱动配置（`onboarding_config.json` v3.0），Popup 弹窗 + ControlHighlight 边框 + Placement 自适应定位。窗口失焦自动收起避免孤立窗口，恢复后自动定位到当前步骤。纯内存示例数据注入（ADR-008），引导期间不产生磁盘文件
- **拖拽换座**：座位排布画布支持拖放交换（`DoDragDropAsync` + `PointerPressed` 模式），拖放期间 CanvasZoomPan 通过 NaN 哨兵机制自动忽略平移。详见 `docs/DragDrop.md`
- **教师/学生视角导出**：`LayoutPerspective` 枚举（StudentView / TeacherView），Excel/CSV/PDF/PNG 导出支持选择视角，座位位置标签按视角翻转
- **`RemoveStudentCommand`**：可撤销的学生移除命令（`IUndoableCommand`），集成到 CommandHistory 支持撤销/重做
- **i18n 管理脚本**（`scripts/i18n.py`）：Python 3，支持 .resx 三文件同步 CRUD + `Resources.Designer.cs` 自动生成。自动备份到 `Lang/.backup/`（已 gitignore）。45 个单元测试。完整文档 `scripts/ToolsCollection.md`
- **版本号管理脚本**（`scripts/version.py`）：Python 3，统一管理 App 版本 / 文件格式版本 / 策略清单版本 / 引导配置版本。`bump-file` 自动同步 JSON + Model 类 + JsonStudentWriter。26 个单元测试。文档 `scripts/ToolsCollection.md`
- **策略配置清理**（`ConfigCleanupService`）：自动检测并清理无效策略配置（已删除的数据集/会场），集成 `NoRepeatDeskMateHistoryLoader` 历史清理
- **引导重启**：`Settings_RestartGuide` 设置入口，用户可手动重新运行启动引导
- **Guide 样式系统**（`Guide.axaml`）：Popup 主体、箭头、ControlHighlight 边框的完整样式定义
- ADR-008 — 引导系统纯内存示例数据注入决策记录
- `docs/DragDrop.md` — Avalonia 12 拖放实现模式与 CanvasZoomPan 交互记录
- `docs/ONBOARDING_GUIDE.md` — 引导系统设计文档
- `docs/StrategyDataResilience.md` — 策略数据韧性文档

### Changed
- **引导系统重构**：从硬编码 7 步改为 JSON 驱动 19 步启动引导 + 页面引导。步骤定义声明式（titleKey/descKey/target/placement），零 C# 硬编码。引导完成状态持久化到 `AppSettings.CompletedPageGuides`
- **页面切换动画优化**：从 CrossFade（闪烁）改为 Slide 动画（200ms），引导导航跳过动画直接切换
- **MainWindow**：侧栏整合到 `MainShellViewModel`，新增 `Activated`/`Deactivated` 事件转发给 `OnboardingService`
- **SeatingArrangement**：座位画布重构支持拖放 + 创建空布局 + 手动快照 + 策略消息面板折叠。新增 ~230 行交互逻辑
- **VenueConfiguration**：`NewVenue()` 取消飞行中的 `SelectVenueAsync` 消除竞态条件
- **Settings**：外观/行为分组重构，最大快照数可配置，新增引导重启入口
- `IApplicationFacade` 扩展：`DeleteStudentFromDatasetAsync`、`CleanupInvalidStrategyConfigsAsync`、`LoadCompletedGuidePagesAsync` / `MarkGuidePageCompletedAsync`
- `CanvasZoomPan` 重构：NaN 哨兵机制兼容拖放，缩放/平移/拖放三模式平滑切换
- `App.axaml.cs` 重构：启动流程 7 步标准化（语言→XAML→DI→TopLevel→Dialog→Watchdog→InputNormalizer→Settings）
- 所有 `.axaml` 视图添加 `x:Name` 以支持引导系统的目标解析
- 发布脚本增强：多平台打包改进

### Fixed
- 修复侧栏拖动范围越界
- 修复引导 Popup 失焦后仍可见的孤立窗口问题（窗口状态同步机制）
- 修复引导页面切换时 target 解析失败（先导航后解析 x:Name 顺序修正）
- 修复策略配置页引导中 ToggleSwitch 未被框中的问题
- 修复初次启动时配置文件未创建导致引导不显示
- 修复参数缺失导致的策略配置加载失败
- 修复快照轮转删除逻辑
- 修复控件边框渲染不显示的问题
- 修复无法拖动座位的问题
- 修复 `Guide_Seating_Select_Title` / `Guide_Seating_Select_Desc` 在 Designer.cs 中存在但 .resx 缺失的问题
- 修复 .resx 文件 XML 注释影响解析器的问题
- 修复 `JsonStudentWriter.cs` 硬编码 `Version = "1.0"` 与 roster `1.1` 不一致

## [1.1.0] — 2026-06-14

### Added
- **依赖策略系统**：`IDependentSeatingStrategy` + `IRandomFillContext` 接口，策略在 RandomFill 分配循环内评估，支持 Approve / Reject / Handled 三态响应
- **3 个新策略**：
  - `GenderRestrictedSeatStrategy` — 座位级性别限制，不匹配时自动重定向到匹配性别的受限空座
  - `NoRepeatDeskMateStrategy` — 基于历史快照防止过去同桌再次相邻
  - `DefragStrategy` — 后置碎片整理，将后排无约束学生前移填空隙（默认关闭）
- **能力声明系统**（`Capability.cs` + `IFixedSeatCapability`）：策略在 manifest.json 中声明能力，运行时校验。插件可通过 `TryMarkFixed` 保护座位不被后续策略移动
- **历史感知加载器**：
  - `FrontRowHistoryLoader` — 从快照恢复学生前排座位历史，跨会话轮换惩罚生效
  - `NoRepeatDeskMateHistoryLoader` — 从快照提取过去同桌对，供同桌不重复策略使用
- **`SeatAdjacencyHelper`** — 共享座位邻接判定（Grid/Polar/Freeform 三种布局统一判定 + 桌边界感知）
- `PluginPackageConfigService` — 插件策略配置存储路由（与内置策略物理分离）
- `PluginEnables` — 运行时启用状态管理（`data/enables.json`）
- `PluginManager` 支持单个包热重载（`RefreshPackageAsync`）和策略级启用/禁用（`SetStrategyEnabledAsync`）
- ADR-007 — 多策略插件包架构决策记录
- ADR-006 补充 — 依赖策略三态模型、能力声明系统
- 策略执行消息系统：策略可在执行期间通过 `LogWarning`/`LogError` 报告警告/错误，UI 侧栏展示

### Changed
- **DeskMate 同桌策略重写**：从独立策略改为依赖策略，三级协调分配（充足→挺挪→部分+警告），成功率大幅提升
- **策略管道模型**：从 `后可覆盖（override）` 改为 `按优先级填空（Fill-in-Order）`，Priority 降序（高→先执行）
- **Priority 语义反转**：数值越大越先执行（旧版：越小越先），FixedSeat=100 → RandomFill=1 → Defrag=0
- **插件系统重构**：从单策略插件改为多策略插件包架构（`plugins-manifest.json` + 策略 `manifest.json` 双层清单），支持一个包承载多个策略和热插拔。新增 `.ap-plugin` 打包格式
- `PluginManifest` 类型已删除，由 `PluginPackageManifest`（包级）+ 策略 `manifest.json`（策略级）替代
- 插件清单格式从 `plugin.manifest.json` 改为 `plugins-manifest.json`
- 插件包扩展名从 `.apairplugin` 改为 `.ap-plugin`
- `IPluginSeatingStrategy` 新增默认接口实现（`Category` / `Version`）
- `IsFixed` 从只读改为可设置（`IPluginSeat.IsFixed { get; set; }`）
- `CircularHistory` 容量从 3 增至 10，新增 `Resize()` 方法和 `Add()` 去重
- ZIP 安全校验增强（条目数 / 压缩比 / 总大小 / 路径遍历防护）
- 策略配置页重构：独立 / 依赖策略分组展示，竖线层级指示器
- 座位安排页新增加策略消息面板（可折叠）+ 修改历史时间线
- 侧栏移除折叠功能
- 配置路由：内置策略 → `AppData/StrategyConfig/`，插件策略 → `Plugins/{pkgId}/{strategyPath}/`
- `JsonSerializerOptions` 统一为 `JsonOptions` 静态池（消除每次序列化的重复分配）
- `GetStrategiesAsync` 新增 30 秒短期缓存
- `[ObservableProperty]` 字段全面转换为 C# 13 partial 属性语法

### Fixed
- 配置读写路径不一致：`SaveStrategyConfigAsync` 正确路由插件策略到 `PluginPackageConfigService`，`ApplyCodeBlockConfigsAsync` 同步路由
- `CircularHistory.Add` 无去重导致快照回滚时历史膨胀
- DeskMate 腾挪操作污染 `RecentSeatHistory`（新增 `TryAssignSeat(updateHistory: false)` 重载）
- `SaveDirtyBlockEditors` 发后即忘 → await 化
- `IdentifyFrontRowSeats` 逻辑在 `FrontRowHistoryLoader` 和 `FrontRowRotationStrategy` 中重复 → 提取到 `SeatGeometryHelper`
- `ValidateZipSafety` 在 `PluginManager` 和 `PluginPackage` 中重复 → 各自独立维护（架构约束）
- 所有 `Dispose()` 补充 `GC.SuppressFinalize(this)`（8 处）
- `CancellationToken` 未转发（6 处）
- 未使用的局部变量 / 参数清理（10+ 处）
- `ConfigBlockRowViewModel` MVVMTK0042 转换后 CodeBlock 属性丢失（CS0103）→ 手动修复为 partial 属性

### Obsoleted
- 旧 `plugin.manifest.json` 单策略格式不再被识别

## [1.0.0] — 2026-06-07

### Added
- 导航区页面可导航性管理（`Data/page_navigation.json`），支持禁用页面并提示原因
- 确定性构建（`<Deterministic>true` + `<PathMap>`），相同源码产生相同 DLL
- 构建时自动注入 git commit hash 到版本号（MSBuild target `GenerateGitCommit`）
- `Data/page_navigation.json` 嵌入资源，控制各页面启用/禁用
- `Nav_PluginDisabled` 资源键（zh-CN: 插件系统尚未就绪 / en-US: Plugin system not ready）

### Changed
- 关于页面版本号改为 `about.json` + git commit hash（格式 `1.0.0+af52bf7`）
- 人员管理数据集交互重构：点击侧栏即加载、保存直接写入、切换数据集检测未保存修改
- 人员管理表格新增删除行按钮、底部空行（写完一行加一行）、保存时验证空行
- 保存前检查空行是否有未完成数据，弹窗确认

### Fixed
- 新建会场时配置区数据未清空的并发问题（取消旧 CTS + 检查取消令牌）
- 人员管理新增行布局错误（DockPanel 子元素顺序）
- 策略配置数据块 UI 硬编码中文字符串修正为 i18n（`ConfigBlock_Dataset`、`ConfigBlock_Venue`）
- 快照回滚失败异常消息去硬编码中文
- 页面禁用按钮 ToolTip 不显示（`IsEnabled=False` 改用 `Opacity`）
- `page_navigation.json` 资源加载（`AssetLoader` → `Assembly.GetManifestResourceStream`）
