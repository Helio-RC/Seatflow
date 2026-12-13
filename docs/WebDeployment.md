# SeatFlow Web 部署（WASM）

SeatFlow 浏览器版基于 Avalonia WebAssembly（`net10.0-browser`），产物为纯静态站点
（`wwwroot/`），可部署到任意静态托管（Nginx、CDN、GitHub Pages、OSS、S3……）。

> **状态**：Web 版已正式部署于 `https://online.seatflow.work`（OSS 版本化目录 + Cloudflare KV 切换 + `online_worktable` Worker 代理）；预发布/手动发布不进入发布流水线。

## 构建与发布

```bash
# 前置：一次性的 .NET workload（每台构建机）
dotnet workload install wasm-tools

# 发布（产物：src/SeatFlow.Browser/bin/Release/net10.0-browser/publish/wwwroot）
dotnet publish src/SeatFlow.Browser -c Release

# 或使用统一脚本（打出 SeatsFlow-xxx-web.tar.gz；缺 workload 时会直接报错）
cd scripts/build
./publish.sh web Release
```

> ⚠️ **`wasm-tools` 必须安装**：缺少时 `dotnet publish` 仍会“成功”，但原生库
> （SkiaSharp/HarfBuzz）不会被链接（日志出现
> `@(NativeFileReference) ... won't be linked in`），部署后启动即白屏，Console 报
> `TypeInitialization_Type, SkiaSharp.SKImageInfo`。
> **产物自检**：`_framework/dotnet.native.*.wasm` 正常约 9 MB（未链接只有约 3 MB）。
> 外部构建平台（Cloudflare Workers Builds、其他 CI）同样需要先安装该 workload，
> 参考 `.github/workflows/unit-tests.yml`。

## 部署要求

- **跨源隔离**：默认单线程变体（`WasmEnableThreads=false`）不需要 COOP/COEP；
  多线程变体虽在构建/渲染上可用，但当前 Avalonia 版本下 UI 输入失效，暂不采用
  （见下方「多线程实测」）。若未来重试多线程，则必须携带以下响应头（并启用
  `WasmEnableThreads=true`）：
  ```
  Cross-Origin-Opener-Policy: same-origin
  Cross-Origin-Embedder-Policy: require-corp
  ```
- **MIME 类型**：`.wasm` → `application/wasm`（大部分现代服务器默认正确）
- **CSP**：若启用 Content-Security-Policy，需允许 `wasm-eval`（或 `unsafe-eval`）
- **压缩**：发布产物自带 `.br/.gz` 副本（参考 `wwwroot/*.br|*.gz`），CDN/服务器启用
  Brotli 压缩可使初始下载减 60-70%（当前产物 ≈ 47MB 原始 / ≈ 18MB `.br`）；
  发布流水线校验 `.br` 产物存在（`publish-web.yml`），缺失即失败
- **路径**：默认相对路径部署；若部署在子路径，保持 `wwwroot` 目录结构整体上传

## 启动加载页

`wwwroot/index.html` 在 `#out` 内提供 SeatFlow 启动加载页（`.avalonia-splash`）：
显示「正在下载应用资源 x/y」进度条、首次加载体积提示与启动/失败状态。进度来自
.NET WASM 运行时的 `onDownloadResourceProgress`（`main.js` 经 `withModuleConfig` 注册，
按已完成资源数计数）；进度条取高水位单调推进（运行时按已发起下载数动态扩充分母，直接
相除会在批次边界回跳），满格去抖 500ms 后切换为「正在启动应用…」，启动异常时提示刷新重试。

- 文案跟随 `navigator.language`（中/英），配色跟随 `prefers-color-scheme`（应用「方格纸」令牌）
- 运行时资源加载成功后，`main.js` 向 `https://api.seatflow.work/api/app/online/launch` 上报一次
  下载计数（`downloads` 计数器 +1，与官网下载页共用统计）；`no-cors` fire-and-forget，
  失败不影响启动。`localhost` / `127.0.0.1` 等 loopback 环境不上报，避免本地开发污染线上数据。
  该地址唯一来源是 `src/SeatFlow.Core/SeatFlowEndpoints.cs` 的 `OnlineLaunchUrl`——`main.js` 是静态资产、
  无法共享 C# 常量，改地址时两处必须同步
- Avalonia 接管渲染时会寻找 `.avalonia-splash` 并添加 `splash-close` 类淡出（`AvaloniaView`
  约定）——**类名与 `splash-close` 样式不可删改**，否则加载页不会消失
- 图标 `wwwroot/icon.webp`（144×144，由 `SeatFlow.Presentation.Avalonia/Assets/icon_with_background.png` 转码压缩）

## 在线版托管（online.seatflow.work）

```
浏览器 → https://online.seatflow.work（Cloudflare Worker `online_worktable`）
           ├─ KV ONLINE_KV.current = 当前版本号（isolate 缓存 60s，故障回退上次可用版本）
           ├─ 回源 OSS 私有桶 seatflow-download 的 online_worktable/<version>/<wwwroot 相对路径>
           └─ Accept-Encoding: br → 优先取 <key>.br（缺失回退原文件）；Range 请求走原文件
```

- **发布条件**：仅正式版（`version.json` 不含 `-`）。`release.yml → publish.yml` 成功后，`publish-web.yml` 自动接力构建 `SeatFlow.Browser` 并发布；预发布与手动发布不进入流水线（未发布的 wasm 本地自测）。
- **上传内容**：`wwwroot` 全部原文件 + `.br`，跳过 `.gz`/`.map`；对象键 `online_worktable/<version>/<相对路径>`（`scripts/ci/upload_web_oss.py`）。
- **原子切换**：全部对象上传并通过完整性校验（key/大小全量比对）后才写 KV `current`；上传失败不影响线上旧版本。
- **缓存与索引**：内容哈希文件 `immutable`（1 年），入口文件 `no-cache`；统一 `X-Robots-Tag: noindex` + 合成 `Disallow: /` 的 robots.txt。
- **保留策略**：发布成功后保留最近 5 个版本目录（`--keep 5`），KV `current` 指向的版本永不删除。
- **回滚**（秒级，需 CF 凭证）：

  ```bash
  CF_ACCOUNT_ID=... CF_API_TOKEN=... \
  python3 scripts/ci/upload_web_oss.py --version <旧版本号> --switch-only
  ```

- **生效延迟**：KV 最终一致 + Worker isolate 缓存 60s，全局切换通常 < 2 分钟。
- **发布排障**：

  | 现象 | 原因 |
  |------|------|
  | 部署后白屏 / `SkiaSharp.SKImageInfo` | 构建缺少 wasm-tools（`dotnet.native.*.wasm` < 5MB，workflow 已前置校验） |
  | `/` 返回 503 | KV `current` 未写 / 写入失败 |
  | 500 `Missing OSS credentials` | Worker secrets 未下发（`worker-secret-sync` 未覆盖该 Worker） |
  | 切换后仍是旧版 | KV 传播中，等待约 2 分钟后重试 |
  | `.wasm` 返回 `application/octet-stream` | 请求未经过 Worker（检查 `X-Served-By`） |

## PWA 与离线缓存

Web 版是一个可安装的 PWA：浏览器地址栏/菜单点「安装」后以独立窗口（`display: standalone`）运行，
**在线访问过一次之后断网仍能启动**（数据本就在 IndexedDB 里，不依赖网络）。

| 文件 | 作用 |
|---|---|
| `wwwroot/manifest.webmanifest` | 名称、图标、`display: standalone`、`start_url`/`scope` = `./`（相对路径，子路径部署同样成立） |
| `wwwroot/sw.js` | Service Worker，作用域 = 脚本所在目录 |
| `wwwroot/icons/*.png` | 192 / 512 / maskable-512 / apple-touch-180（由 `Assets/SF_icon_mini_background.png` 派生） |
| `main.js` | `window.load` 后注册 `./sw.js`；启动后把本次实际加载过的资源 `postMessage` 给 SW 预热缓存；注册/预热失败只 warn，不影响启动 |
| `index.html` | 15s 兜底：一直没有进度回调（模块或运行时资源加载失败）时把加载页切到错误态，避免永远停在 0% |

请求分流（只处理同源 GET，跨源与 Range 请求完全放行）：

| 请求 | 策略 |
|---|---|
| 导航（`mode === 'navigate'`） | network-first，失败回退缓存的 `index.html` |
| 入口：`index.html`、`app.css`、`main.js`、`manifest.webmanifest`、`sw.js`、`_framework/dotnet.js`（**版本清单内嵌于此**）、`_framework/dotnet.boot.js`、`_framework/blazor.boot.json` | network-first（这些不带内容指纹，cache-first 会把用户钉在旧运行时） |
| 带指纹资源：文件名匹配 `\.[a-z0-9]{10}\.(wasm\|js\|dat)$` | cache-first（同名即同内容）。**卫星资源也带指纹**（`_framework/en-US/…resources.xxx.wasm`），因此同样 cache-first；`ENTRY_DIR_MARKERS`（`_framework/en-US/`、`_content/`）只是「某天不再带指纹」时的兜底 |
| `_content/Avalonia.Browser/*.js` | network-first（无指纹） |
| 其它同源静态（图标、字体等） | 先回缓存、后台更新 |

> **为什么要「页面回填」**：Service Worker 只能拦截它接管之后的请求。`_framework/dotnet.js`
> 被 `main.js` 静态 `import`，连同首批运行时资源都在注册/接管之前就已下载完，光靠 install
> 预缓存会缺这几个文件 —— 表现为「在线看过一次、断网再打开卡在加载页」。因此 `main.js`
> 启动成功后按 `performance` 的资源列表增量 `postMessage({type:'sf:precache'})`，
> SW 侧用 `cache: 'no-cache'` 回源（通常命中 304，几乎不额外下载）。

缓存名固定为 `sf-shell-v1` / `sf-assets-v1`；`activate` 只清理 `sf-*` 前缀的旧缓存（不碰同源其它 SW 的缓存）。
版本一致性：每次导航后取版本清单的 SHA-256 与缓存摘要比对，**变化时只打标记**，
在下一次导航开始时才清空 `sf-assets-v1`——页面加载中途删除会抹掉新一代刚写入的条目。

> **本项目的版本清单在 `_framework/dotnet.js`**（.NET 10 独立 WASM 把资源名与哈希内嵌在这里，
> 产物中**没有** `blazor.boot.json`）。`sw.js` 的 `VERSION_PROBES` 依次尝试
> `dotnet.js` → `dotnet.boot.js` → `blazor.boot.json`，取第一个可用的，兼顾其它发布布局。
>
> **探测会排除 HTML 兜底页**：CDN/Worker/SPA 常把「未知路径」回成 200 的 HTML 页，若拿它算摘要，
> 版本信号会失真（内容恒定 ⇒ 新版本永不清理；内容变动 ⇒ 误清缓存）。因此 `fetchVersionDescriptor`
> 校验 `content-type`（`text/html` / `application/xhtml+xml` 直接跳过），再按首字节兜底
> （去掉 BOM 与前导空白后是 `<` 即视为 HTML），并拒绝 0 字节或 >8 MB 的异常响应。
> 被跳过时只 warn 一次（`descriptorWarned`），不会刷屏。

更新是静默的（`skipWaiting` + 立即接管），不打断当前会话，用户下次打开即新版本。
Service Worker 自身与 manifest 必须可重校验：`/sw.js`、`/manifest.webmanifest` 的响应头应为
`Cache-Control: no-cache`（浏览器对 SW 脚本自身有 24h 上限兜底，但仍会明显滞后），可用
`curl -I https://online.seatflow.work/sw.js | grep -i cache-control` 核对。

> **Avalonia 自带 SW 已显式关闭**：`StartBrowserAppAsync("out", new BrowserPlatformOptions { RegisterAvaloniaServiceWorker = false })`。
> 12.2.1 的该选项默认即为 `false`，显式写出是为了防止升级后默认值变化，让 `avalonia-sw.js`
> （仅「流式保存」回退，而 SeatFlow 的保存走自写 `js/files.js`）抢走同一根作用域。
> 选项必须从这个重载传入：`AppBuilder.With(...)` 会替换浏览器初始化准备好的选项实例。

排障：

| 现象 | 先查什么 |
|---|---|
| 装不上 / 无安装入口 | manifest 是否可解析（DevTools → Application → Manifest）；三个图标是否 200；页面是否 HTTPS |
| 更新后仍是旧版 | `_framework/dotnet.js` 是否被中间层缓存（应为 no-cache）；DevTools → Application → Service Workers 点 Update |
| 离线白屏 | Application → Cache Storage 是否只剩 shell（说明资产没缓存成功）；Network 面板看 `_framework/**` 是否 `(ServiceWorker)`；Console 看预热是否报错 |
| 保存/下载异常 | SW 是否拦截了不该拦的请求（跨源、Range 必须放行）；`avalonia-sw.js` 是否被意外注册 |

## 平台差异（Web vs 桌面）

| 能力 | 桌面 | Web |
|---|---|---|
| 数据存储 | AppData 文件系统 | IndexedDB（`seatflow`/`files`） |
| 数据迁移 | `.seatsets` 文件 | `.seatsets` 打包下载/上传（等价） |
| XLSX 导入/导出 | EPPlus | ✅ EPPlus（WASM 验证通过） |
| PDF 导出 | QuestPDF | ❌（WASM 下 QuestPDF 不可用） |
| 图片导出 | SkiaSharp | ❌（WASM 下 SkiaSharp 不可用） |
| 自动更新 / Watchdog / 单实例 | Velopack 等 | 不适用（已移除） |
| 数据目录设置 | 路径选择 | 隐藏（无文件系统） |
| 文件拖放导入 | OS 文件拖放 | 浏览器文件拖放（先落 MEMFS 临时路径，复用按路径导入管线） |
| 关闭/刷新未保存提示 | `Window.OnClosing` + `CanLeaveAsync` | `beforeunload` + `WebUnsavedChangesGuard` 脏状态镜像 |
| 对话框 | 模态 Window | 窗口内 overlay |
| 换页动画 | 淡出/淡入（`MainShellViewModel.RunTransitionAsync`） | 直接切换（禁用动画，降低 WASM 渲染开销） |

Web 版在设置页隐藏"更新卡片"，并隐藏"存储"卡片里的**数据目录**一行（本地路径概念不适用）；
快照上限、数据统计与"删除数据"两端都可用。导出菜单隐藏 PDF/图片格式。

## 移动端（手机浏览器）

浏览器壳支持手机纵向（360–430px 为主，横屏尽力而为），与桌面共用同一响应式三档布局（ADR-015）：
≤600px 为手机档（底部 Tab 导航、页面面板全屏覆盖 + 返回头部、命令栏收进 `⋯` 溢出菜单）；
600–900px 为紧凑档（侧栏与页面面板转抽屉）；对话框按视口钳制并在内容超高时滚动。
`index.html` 使用 `width=device-width, initial-scale=1.0` viewport，无需额外配置。

已知限制：系统返回键 / 浏览器 history 未集成（全屏面板使用显式「返回」按钮）；
引导卡片按最大 420px 设计宽渲染（窄视口由 Popup 自动翻转兜底）；
宽表格（会场 Freeform 坐标表、人员名单）在手机档使用横向滚动。

## JS 互操作桥

模块（`wwwroot/js/`）由浏览器壳启动时 `JSHost.ImportAsync` 加载：

- `interop.js`（`sf.idb`）— IndexedDB：相对路径即 key（`Venues/…`、`Rosters/…`、
  `Assignments/…`、`StrategyConfig/…`、`AppSettings.json`），内容以 base64 桥接
- `files.js`（`sf.files`）— 文件选择（`<input type=file>`）与 Blob 下载
- `lifecycle.js`（`sf.lifecycle`）— `beforeunload` 未保存提示（C# 定时镜像当前页 `IsDirty`）

## 运行验证

```bash
dotnet serve -d src/SeatFlow.Browser/bin/Release/net10.0-browser/publish/wwwroot
# 打开 http://localhost:PORT
```

注意：Avalonia WASM 渲染依赖 **WebGL（CanvasKit）**。Headless/CI 无 GPU 环境
（SwiftShader 未启用）会报 `HTMLCanvasElement.getContext returned null`——
这是环境限制，真实浏览器（Chrome/Edge/Firefox）可直接使用。

## 多线程实测（WasmEnableThreads，2026-09-16）

**结论：可构建、可启动、可渲染，但 UI 输入永久失效 → 暂不启用（保持单线程）。**
（2026-10-02 于 Avalonia 12.1.3 复测：根因未修复，结论不变——见下方「复测」小节。）

### 根因：MT 输入队列不唤醒 dispatcher（上游 Avalonia 缺陷）

MT 模式下 Avalonia 的输入链路（Avalonia 12.1.2，main 分支同码，均未修复）：

1. `BrowserAppBuilder.StartBrowserAppAsync` 检测到线程可用且
   `BrowserPlatformOptions.PreferManagedThreadDispatcher != false` 时，会**新建一个托管线程**
   承载整个 Avalonia（`App.Run` → `Dispatcher.MainLoop` →
   `ManagedDispatcherImpl.RunLoop`），而 UI 主循环空闲时阻塞在 `_wakeup.WaitOne()`。
2. `WindowingPlatform.Register` 此时创建 `ManualRawEventGrouperDispatchQueue` 并交给
   `ManagedDispatcherImpl` 作为输入提供者。
3. DOM 输入事件由 JS 主线程触发 JSExport → `BrowserInputHandler.ScheduleInput` →
   `RawEventGrouper` → `ManualRawEventGrouperDispatchQueue.Add`。
   **该 `Add` 仅入队，不调用 `Signal()`/`Post()`**（对比单线程路径
   `AutomaticRawEventGrouperDispatchQueue.Add` 会 `Dispatcher.Post(...)` → `Signal()`）。
4. 于是：dispatcher 线程睡着 → 无人唤醒 → 队列永不排空 → 所有输入无响应；
   只有恰好有其他 Dispatcher 活动（timer/post/`InvokeAsync`）时才顺带被处理。

**验证实验（决定性）**：MT 构建中点击“暂不开启”无反应（事件已进入队列）；
随后调用一次 `CanvasHelper.OnSizeChanged`（内部 `Dispatcher.UIThread.InvokeAsync` 会 Signal），
**先前排队的点击立即生效**——弹窗关闭、引导打开。证明事件确实只在队列中等待唤醒。

### 验证环境与结果

（Chrome 153 headless + SwiftShader 软件 WebGL，COOP/COEP 已开启）

| 检查项 | 结果 |
|---|---|
| `WasmEnableThreads=true` 构建 | ✅ 成功（切换到 `Microsoft.NETCore.App.Runtime.Mono.multithread` 运行时包） |
| 线程运行时加载 | ✅ `dotnet.native.worker.*.mjs`（`Module.PThread`，pthreads=8） |
| `crossOriginIsolated` / `SharedArrayBuffer` | ✅ true / 可用 |
| 应用启动与渲染 | ✅ canvas 正常绘制（画布已 `transferControlToOffscreen` 到 worker） |
| DOM 输入事件到达 | ✅ 可信 `pointerdown/up/click` 均到达 `avalonia-native-host` |
| **Avalonia UI 响应** | ❌ 点击/键盘无反应，直到 dispatcher 被外部唤醒 |
| 最小复现（官方 Avalonia 12.1.2 最小应用 + MT） | ❌ 同样现象 → 非 SeatFlow 特有问题 |

- 对照：同一应用单线程构建下，相同点击可正常关闭对话框/进入引导。
- 上游背景：Avalonia #15709（"rest of the backend isn't MT-ready…"）、#15849（输入重构，
  但未覆盖手动队列唤醒）、#18213（MT + TextBox 仍未修复）；最新稳定版 12.1.2 为项目当前版本。
- 若要启用 MT，需要上游修复（在 `ManualRawEventGrouperDispatchQueue.Add` 中唤醒 dispatcher），
  或在应用侧规避（例如周期性 `Dispatcher.UIThread.Post` no-op 以保持轮询——不推荐，开销与侵入性大）。
- 复测方法：改 `WasmEnableThreads=true` 后发布，使用带
  `Cross-Origin-Opener-Policy: same-origin` + `Cross-Origin-Embedder-Policy: require-corp`
  的静态服务器；等待上游 MT 输入问题修复后重新评估。
- 排障注意：任何 Web 构建（含单线程）都必须安装 `wasm-tools` workload，否则
  `WasmBuildNative` 不会执行、原生库（Skia/HarfBuzz）不链接：单线程下报
  `TypeInitialization_Type, SkiaSharp.SKImageInfo`，MT 下 worker 内
  `pthread_self()` 抛 `DllNotFoundException: *`。（`scripts/build/publish.sh web`
  已加前置校验与日志检测。）

### 复测（2026-10-02，Avalonia 12.1.3）

**结论不变：UI 输入仍永久失效，继续禁用 MT（保持 `WasmEnableThreads=false`）。**

- 构建与运行：`-p:WasmEnableThreads=true` 发布成功（产物含 `dotnet.native.worker.*.mjs`，
  pthread worker 启动）；COOP/COEP 服务器下 `crossOriginIsolated=true`，应用可启动、
  可渲染（console 有 NavigationService 启动日志与软件 WebGL 警告，无托管异常）。
- **输入复测（决定性）**：CDP 可信事件点击「Not Now」按钮无响应（弹窗不关闭）；
  触发窗口 resize（dispatcher 有一次活动）后再点击仍无响应。与 2026-09 根因一致：
  MT 输入队列（`ManualRawEventGrouperDispatchQueue`）不唤醒 dispatcher，12.1.3 未修复。
- 另观察到该会话首次加载时主线程完全无响应（HTML 后无后续资源请求、CDP
  `Runtime.evaluate` 超时）；浏览器重启后重载可正常启动——MT 路径存在额外不稳定性。
- 复测产物：`/tmp/seatflow-web-mt`（不入库）；截图 `assets/after/mt-*-probe.png`（gitignored）。
- 复测步骤：`dotnet publish src/SeatFlow.Browser -c Release -p:WasmEnableThreads=true
  -p:WasmBuildNative=true -o /tmp/seatflow-web-mt`，用带 COOP/COEP 的静态服务器
  （`Cross-Origin-Opener-Policy: same-origin` + `Cross-Origin-Embedder-Policy: require-corp`）
  与 CDP 可信点击验证；待上游修复后再次复测。

## 已知限制

- **黑屏排查清单（按优先级）**：
  1. **COOP/COEP 缺失** → `TypeInitialization_Type, SkiaSharp.SKImageInfo`
     （多线程变体未选中，见"部署要求"）。Console 校验：`crossOriginIsolated` 应为 `true`。
  2. **WebGL 不可用** → `Failed to create render target` / `HTMLCanvasElement.getContext
     returned null`。`chrome://gpu` 检查 WebGL2；虚拟机/远程桌面/关闭硬件加速时黑屏。
     开启硬件加速，或 `chrome://flags` → `unsafe-swiftshader` (Chrome 128+)。
  3. **虚拟化 GPU（远程桌面/云桌面）**：`chrome://gpu` 显示 WebGL "Hardware accelerated"
     但仍黑屏，且 Console 有 `WebGL: INVALID_ENUM: getParameter: WEBGL_debug_renderer_info
     not enabled`，同时全部浏览器/全部 SkiaSharp 版本均 `TypeInitialization_Type，
     SkiaSharp.SKImageInfo` —— 这是虚拟 GPU 向 Skia 提供伪支持、GL 接口装配失败的典型
     组合。**此类环境 Avalonia WASM 无法运行**（渲染=Skia/CanvasKit(WebGL)，无软件兜底）；
     需物理机直连或 GPU 直通，或使用桌面版。本结论经纯 Skia 探针（不经 Avalonia）
     对照验证：虚拟 GPU 环境下 SkiaSharp 3.119.4 与 4.151.1 均初始化失败。
  4. 对照基线：官方 `avalonia.xplat` 模板无 COOP/COEP 或无 WebGL 时同样失败。

**技术备忘（排障证据链，2026-09-06 实测）**：
- **Skia 链接根因（已修复）**：dotnet/runtime #109289 —— SkiaSharp 原生 `.a` 在 WASM 链接时
  顺序错误导致 `sk_*` C 导出符号缺失 → `TypeInitialization_Type, SkiaSharp.SKImageInfo`。
  修复：Browser csproj 移植官方 Avalonia.Browser.targets 的
  `Issue109289_Workaround`（`_BrowserWasmWriteRspForLinking` 后重排 SkiaSharp
  链接项）。修复后单线程（`WasmEnableThreads=false`）变体即含全部 222 个 Skia 符号，
  **不再需要 COOP/COEP 跨源隔离**。已验证：splash 正常替换、canvas 接管渲染
  （无头软件 WebGL 模式），无任何 ManagedError。
- 无独立窗口：模态对话框为窗口内 overlay（行为与桌面一致，均为模态）
- 剪贴板受浏览器用户手势限制（复制类操作在点击事件内触发）
- 性能：WASM 单线程，策略执行约慢 2-4 倍（200 人级名单目标 <10s）

**白屏无输出根因链（2026-09-12 实测修复）**：

- **根因 1：生命周期接口判断错误（白屏无任何 Console 输出）**。
  浏览器 `BrowserSingleViewLifetime` 实现的是 `ISingleViewApplicationLifetime`
  （`MainView` 属性），而 `App.OnFrameworkInitializationCompleted` 误用 Android 的
  `IActivityApplicationLifetime`（`MainViewFactory`）——该分支在 WASM 下永不匹配，
  初始化块整体被跳过，且不抛异常（表现为 canvas 已创建、纯白、Console 无输出）。
  修复：改用 `ISingleViewApplicationLifetime` 并设置 `MainView`。
  **浏览器端不能构造 `Window`**（`Browser doesn't support windowing platform`），
  因此外壳拆分：`MainView : UserControl`（共享，`Views/MainView.axaml`）+
  `MainWindow : Window`（桌面外壳，仅托管 `MainView`）。
- **根因 2：裁剪默认禁用反射式 JSON** → `JsonSerializerIsReflectionDisabled`。
  修复：Browser csproj 显式 `<JsonSerializerIsReflectionEnabledByDefault>true</...>`
  （SeatFlow.* 已全量 `TrimmerRootAssembly`，反射序列化安全）。
- **根因 3：WASM 禁止同步阻塞等待** → `Cannot wait on monitors on this runtime`。
  `App.Initialize()` 内 `Task.Run(...).GetAwaiter().GetResult()` 必然失败（语言设置丢失）。
  修复：浏览器端跳过该同步路径，在 `SeatFlow.Browser/Program.Main` 于 Avalonia 启动前
  `await` 预加载语言（`App.ApplyLanguage`）。
- **根因 4：`File.Exists` 对相对路径在 WASM 恒为 false** → 每次加载都判定"首次启动"
  （引导反复触发、设置被重写）。修复：`IAppSettingsRepository` 增加存储抽象版
  `ExistsAsync()`，`App` 首次启动检测/默认设置写入改走它。
- **根因 5：无 Console 日志**：`AddSeatFlowApplication(store)` 走 `AddLogging()` 但无
  任何 Provider。修复：浏览器注册 `BrowserConsoleLoggerProvider`（转发到 DevTools Console）。
- **根因 6（M5 修复）：WASM 运行时不加载卫星资源程序集** → 运行时语言切换
  （`Resources.Culture = en-US`）永远回退中性资源（中文）。两个必要条件：
  1. `SeatFlow.Browser.csproj` 设 `<UseSystemResourceKeys>false</UseSystemResourceKeys>`
     —— WASM 发布默认 `true`，会剔除 `.resx` 卫星资源；
  2. `wwwroot/main.js` 创建运行时加 `.withConfig({ loadAllSatelliteResources: true })`
     —— 独立 WASM（非 Blazor）的按需解析无法定位 `_framework/{culture}/` 下的资源文件，
     需预加载把卫星程序集注册进资源清单。
  验证：en-US 下 `Resources.Settings_Title == "Settings"`，全 UI 英文（M5 明暗 × 中英矩阵截图）；
  zh-CN 下恢复中文。语言在 `Program.Main` 于 Avalonia 启动前异步预加载（根因 3）。
- **CJK 字体**：WASM 无系统字体，Inter 无 CJK 字形 → 中文显示为方块。
  修复：字体库嵌入 `Assets/Fonts/NotoSansSC-Regular.otf`（约 8MB，仅 `net10.0-browser`
  TFM 打包；SIL OFL 1.1，`Assets/Fonts/LICENSE.txt`），Browser 启动时注册
  `FontManagerOptions.FontFallbacks`，配合 `fonts:Inter#Inter` 主字体。桌面端不使用该字体。
