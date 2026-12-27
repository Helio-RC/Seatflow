# Web 端 PWA（可安装 + 离线启动）设计

- 日期：2026-12-09
- 状态：已实施（2026-12-09；与本文件的差异见文末「实施期修正」）
- 范围：`src/SeatFlow.Browser`（WASM 静态站），不改桌面端

## 意图与原因

`online.seatflow.work` 目前只是一个普通网页：每次打开都要走一遍 ~18 MB 资源下载，
且无法像应用一样常驻在桌面/主屏幕。目标是让它成为**可安装的 PWA**——用户点
「安装」后以独立窗口运行，首次访问后**断网也能启动**，数据本来就存在 IndexedDB 里，
离线可用是真正成立的（不是只换个壳）。

启动页那句「首次打开需要下载约 18 MB 应用资源，之后访问将直接从缓存秒开」
目前依赖浏览器 HTTP 缓存（不可控、可能被清）。引入 Service Worker 后这句承诺才
由我们自己兑现。

## 目标

1. 浏览器（Chrome / Edge / Android Chrome / iOS Safari 添加到主屏幕）识别为可安装应用。
2. 独立窗口启动（`display: standalone`），有名称、图标、主题色。
3. 首次访问后断网可启动并完整使用（导入/排座/导出仍走 IndexedDB 与本地计算）。
4. 新版本部署后**静默更新、下次启动生效**，不打断会话、不丢未保存数据。

## 非目标

- 不做应用内「安装到桌面」按钮/横幅（`beforeinstallprompt`）——安装入口交给浏览器自带 UI。
- 不做「新版本可用，刷新」提示。
- 不改桌面端、不改 Avalonia UI 层、不新增 resx 文案。
- 不改 CI 发布链路（上传脚本已支持 `webmanifest` MIME）。
- 不追求首屏体积优化（`.br` 协商与 Worker 缓存策略维持现状）。

## 约束（读代码得出，直接决定实现）

| 约束 | 说明 |
|---|---|
| 部署形态 | 静态 `wwwroot` → OSS `online_worktable/<version>/…` → Cloudflare Worker 回源；`.br` 协商；入口文件 no-cache、内容哈希文件 immutable |
| 资源指纹 | `_framework/*` 大部分带内容指纹（`Avalonia.Base.2yk57afi7e.wasm`，卫星资源亦然），但 `dotnet.js`、`_content/Avalonia.Browser/*.js` **不带** |
| 完整性校验 | WASM 运行时按版本清单校验资源；新旧混用会启动失败 → 缓存必须保证清单与资源同代。**实测**：.NET 10 独立 WASM 产物把清单与哈希内嵌在 `_framework/dotnet.js`，没有 `blazor.boot.json` |
| Avalonia 自带 SW | 包内 `avalonia-sw.js` 只做流式下载桥，`BrowserPlatformOptions.RegisterAvaloniaServiceWorker` 默认以站点根为 scope，会和我们的 SW 抢同一 scope |
| 启动页契约 | `.avalonia-splash` 类名与 `splash-close` 隐藏逻辑不可改 |
| 设计令牌 | 颜色只能取令牌：浅 `#f2f4f6` / 深 `#0b1020` / 强调 `#3b5bdb` |
| 无构建期注入 | 纯静态资产，无法在 publish 时写入版本号/文件清单 |

## 方案对比

| 方案 | 内容 | 取舍 |
|---|---|---|
| **A（选定）** | manifest + 图标 + 根作用域 SW，`_framework` 指纹资源 cache-first、入口 network-first、离线回退 `index.html`；安装入口用浏览器 UI | 一次访问后离线可用；改动集中在 `wwwroot` + 一行 `Program.cs`；无需新增 UI |
| B | 只加 manifest + 图标 + 空 fetch 的 SW | 可安装但离线白屏，收益低，且 SW 占着 scope 却没用 |
| C | A + 应用内安装按钮（`beforeinstallprompt` + resx 文案 + 设置页入口） | 可发现性最好，但要动 VM/XAML/i18n 三处，超出「先能装」的范围 |

选 **A**：直接兑现「缓存秒开」的承诺，风险面只在静态资产；C 若后续需要，可在 A 之上叠加。

## 设计

### 1. `wwwroot/manifest.webmanifest`

```json
{
  "id": "./",
  "name": "SeatFlow 座流 · 智能排座系统",
  "short_name": "SeatFlow",
  "description": "本地优先的智能排座工具：会场与名单管理、策略排座、快照历史。",
  "lang": "zh-CN",
  "dir": "ltr",
  "start_url": "./",
  "scope": "./",
  "display": "standalone",
  "orientation": "any",
  "background_color": "#f2f4f6",
  "theme_color": "#f2f4f6",
  "categories": ["productivity", "education"],
  "icons": [ … 192 / 512 / 512 maskable … ]
}
```

- 相对路径（`./`）以便子路径部署也成立；`scope` 与 `start_url` 同源目录。
- `display: standalone` 不选 `fullscreen`（保留系统返回手势与状态栏）。
- `name` 中文优先 + `short_name` 英文（manifest 不支持多语言，与仓库 zh-CN 中性资源一致）。
- 不写 `screenshots`（需要维护多尺寸截图，收益不足以先进来）。

### 2. 图标派生（一次性生成并入库）

源图 `Assets/SF_icon_mini_background.png`（512×512，圆角渐变方块 + 标记 + 字标）。

| 文件 | 尺寸 | 用途 |
|---|---|---|
| `icons/icon-192.png` | 192 | manifest 最小必需尺寸 |
| `icons/icon-512.png` | 512 | 高分屏 / 安装弹窗 |
| `icons/icon-maskable-512.png` | 512 | Android 自适应图标（内容缩到 ~80%，底色取图标边色渐变，避免被圆形遮罩裁掉字标） |
| `icons/apple-touch-icon.png` | 180 | iOS 主屏图标（iOS 不支持 maskable，且会自己加圆角） |

用 SkiaSharp 4.159.0（已在依赖里）离线生成，生成脚本不入库（一次性产物）。
`wwwroot/icon.webp` 保持不动（启动页仍在用）。

### 3. `index.html`

在 `<head>` 增加：

```html
<link rel="manifest" href="./manifest.webmanifest" />
<meta name="theme-color" content="#f2f4f6" media="(prefers-color-scheme: light)" />
<meta name="theme-color" content="#0b1020" media="(prefers-color-scheme: dark)" />
<meta name="mobile-web-app-capable" content="yes" />
<meta name="apple-mobile-web-app-capable" content="yes" />
<meta name="apple-mobile-web-app-title" content="SeatFlow" />
<link rel="apple-touch-icon" sizes="180x180" href="./icons/apple-touch-icon.png" />
```

`.avalonia-splash` 结构与类名不动。

### 4. `wwwroot/sw.js`（scope = 站点根目录）

缓存分两类，名字带版本号便于整体替换：

- `sf-shell-v1`：`index.html`、`app.css`、`main.js`、`js/*.js`、`manifest.webmanifest`、图标、`icon.webp`、`favicon.ico`
- `sf-assets-v1`：指纹化的 `_framework/*`、`_content/*`、`icons/*`

请求分流（只处理同源 GET）：

| 请求类别 | 判定 | 策略 |
|---|---|---|
| 导航（`mode === 'navigate'`） | 任意页面 URL | network-first → 失败回退缓存的 `index.html` |
| 入口文件 | `/index.html`、`/`、`/main.js`、`/app.css`、`/manifest.webmanifest`、`/sw.js`、`/_framework/dotnet.js`、`/_framework/blazor.boot.json`、`/_framework/en-US/*`、`/_content/**` | network-first → 失败回退缓存 |
| 指纹资源 | 文件名匹配 `\.[a-z0-9]{10}\.(wasm\|js)$` | cache-first（命中直接返回；未命中取网络并写入） |
| 其它同源静态 | 图片/字体等 | stale-while-revalidate |
| 跨源、非 GET、Range | — | 不拦截，交给浏览器 |

`install`：预缓存 shell 清单（逐条 `cache.add`，单条失败不阻断整个安装）、`skipWaiting()`。
`activate`：删除 `shell/assets` 之外的所有缓存、`clients.claim()`。

**为什么入口一律 network-first**：Worker 已把入口设为 no-cache，`boot.json` 与
`dotnet.js` 不带指纹，cache-first 会把用户永久钉在旧运行时上。

### 5. 版本一致性（避免新旧混用）

指纹文件名保证「同名即同内容」，所以 `sf-assets` 里的旧条目只会占空间、不会串版本。
但为了不让用户每装一版就多 18 MB：

- 每次导航请求拿到网络响应后，后台依次探测 `dotnet.boot.js` → `blazor.boot.json` → `dotnet.js`（`no-store`，取第一个可用者），
  算 SHA-256 摘要，与缓存的 `__sf/boot-hash` 比对；
- 摘要变化 ⇒ 删除整个 `sf-assets-v1` 缓存，并写入新摘要；
- 摘要相同或离线 ⇒ 不动缓存。

清理发生在**一次新导航之后**，不会打断当前会话（新版本的资源 URL 本来就不同）。

### 6. 注册（`main.js`）

```js
if ('serviceWorker' in navigator && (location.protocol === 'https:' || /^(localhost|127\.0\.0\.1|\[::1\])$/.test(location.hostname))) {
    navigator.serviceWorker.register('./sw.js').catch(err => console.warn('SeatFlow: SW 注册失败', err));
}
```

- 放在 `main.js` 顶部，fire-and-forget，注册失败不影响启动（与现有 launch 上报同一风格）。
- 首次访问时 SW 尚未接管本页，第二次访问起由缓存拦截；这是 SW 的固有语义，不做额外处理。

### 7. 与 Avalonia 自带 SW 的关系

`Program.cs` 的 `BuildAvaloniaApp` 增加：

```csharp
.With(new BrowserPlatformOptions { RegisterAvaloniaServiceWorker = false })
```

理由：`avalonia-sw.js` 只为「流式下载」回退服务，SeatFlow 的保存走自写的
`js/files.js`（Blob + `<a download>`），不经过 Avalonia 的 StorageProvider；
两者都以站点根为 scope，同时注册会互相顶掉，导致缓存时有时无。

### 8. 离线行为

- 断网启动：`index.html` → `main.js` → `_framework` 全部命中缓存；应用读取 IndexedDB 本地数据。
- 上线计数 `reportOnlineLaunch()` 是 `no-cors` fire-and-forget，离线时静默失败（现状）。
- 更新检查 / 遥测等跨源请求不拦截，离线时按原有失败路径处理。

## 风险与兜底

| 风险 | 兜底 |
|---|---|
| SW 缓存导致版本错配（白屏） | 入口与 `boot.json` 走 network-first；`crypto.subtle` 摘要变化即清空资产缓存 |
| SW 自身更新后旧缓存残留 | `activate` 清理非当前缓存名 |
| 本地 / 子路径部署 | 全部使用相对 URL（`./sw.js`、`./index.html`），scope 随脚本目录 |
| `crypto.subtle` 不可用（非安全上下文） | SW 本身要求安全上下文；仍加 `try/catch`，失败就跳过版本清理 |
| iOS Safari 缓存策略不同 | 只保证「可添加到主屏幕 + 二次访问走缓存」，不做 iOS 专属 UI |

## 验证计划

1. `dotnet build src/SeatFlow.Browser` 通过。
2. 本地起静态服务器（`python3 -m http.server`，Debug 产物 `bin/Debug/net10.0-browser/wwwroot`），
   Chrome 打开 `http://localhost:8090/`：
   - DevTools Application → Manifest 可解析、SW 为 `activated` 且 scope `/`；
   - Lighthouse（desktop）PWA 可安装项无阻断性错误；
   - 首次加载完成后切 Network=Offline 刷新，应用仍能进入主界面；
   - 检查 `_framework/*` 命中缓存（SW 返回 `from ServiceWorker`）。
3. 改 `dotnet.js`（模拟新版本）刷新，确认 `sf-assets` 被清空并重新拉取（已用哨兵条目验证）。
4. 桌面端 `dotnet build` 不受影响（`Program.cs` 改动仅 browser TFM）。

## 文档联动

- `docs/WebDeployment.md`：新增「PWA 与离线缓存」小节（manifest/scope/缓存策略/更新与清理/排障）。
- `AGENTS.md`：Web 双壳段落补一句（PWA manifest + 根 scope SW + Avalonia SW 关闭）。
- `CHANGELOG.md`：`[Unreleased] → Added`。
- `docs/INDEX.md`：在 specs 列表登记本文档。

## 留给实施者决定

- 图标生成的具体采样方式（渐变底色取值）与 PNG 压缩质量。
- 预缓存清单是否把 `favicon.ico` / `icon.webp` 一起放进 shell（体积 < 20 KB，倾向放）。
- `sf-shell` 版本号后缀（`v1`）是否需要人工随 SW 逻辑变更递增——SW 脚本字节变化本身就会触发更新，故仅在缓存策略变更时递增。

## 实施期修正（评审 + E2E 后）

1. **「首次访问后断网可启动」需要页面回填**：SW 只能拦截它接管之后的请求，`_framework/dotnet.js`
   与首批运行时资源在注册前就已下载，单靠 install 预缓存不够。实现上 `sw.js` 的 `SHELL_ASSETS`
   补入 `./_framework/dotnet.js`，并由 `main.js` 的 `startOfflineWarmup()` 在启动后把
   `performance` 里的实际资源增量 `postMessage` 给 SW（`sf:precache`），SW 用 `no-cache` 回源补齐。
2. **版本清理改为「下一次导航开始时」**：原设计在导航响应后立刻删 `sf-assets-v1`，与正在写入的
   新一代条目竞态。现改为先打 `./__sf/purge-pending` 标记，下次导航开头才清。
3. **Avalonia SW 的关闭方式**：`AppBuilder.With(new BrowserPlatformOptions{...})` 会替换浏览器
   初始化准备好的选项实例（丢掉 `FrameworkAssetPathResolver`），改用
   `StartBrowserAppAsync("out", new BrowserPlatformOptions { RegisterAvaloniaServiceWorker = false })`。
   12.2.1 该默认值本就是 `false`，显式写出只为防止升级后默认值变化。
4. **分流判定顺序**：指纹判定提到入口判定之前（卫星资源也带指纹），`FINGERPRINTED` 增加 `dat`
   （`icudt_*.dat` 同样带指纹）。
5. **加载失败可见性**：`index.html` 增加 15s 兜底（一直无进度回调则切错误态），避免早期失败永久卡在 0%。
6. **缓存写入 best-effort**：所有 `cache.put` 包 `try/catch`，写缓存失败不改写已成功的网络响应。

## 实施期注记（2026-12-26，Pages 迁移）

- 在线版发布流水线已迁往 Cloudflare Pages Direct Upload（项目 `seatflow-online`；已于 2026-12-27 切域，
  固定别名 Bulk Redirect 待配置；切换与冷备步骤见 `docs/WebDeployment.md`）。`_headers`、顶层 `404.html`、`robots.txt` 成为站点文件，
  SW 的导航缓存/回退键改为根键 `'./'`，不缓存 Pages 对 `/index.html` 的 308 重定向响应；
  `SHELL_ASSETS` 的启动页条目不再列 `./index.html`。缓存名、版本清单探测与版本清理逻辑不变。
- 2026-12-27 首次 production 部署成功，同日完成域名切换；SW 的根键写入进一步限定为导航路径为作用域根（根部署 `/`）
  且 `response.redirected === false`，避免其它 200 HTML 路由覆盖离线启动页。
- 现行托管、发布/冒烟/回滚与 PWA 人工验收说明以 `docs/WebDeployment.md` 与
  `.github/docs/RELEASE_FLOW.md` 为准。
