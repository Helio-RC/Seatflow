# SeatFlow Web 部署（WASM）

SeatFlow 浏览器版基于 Avalonia WebAssembly（`net10.0-browser`），产物为纯静态站点
（`wwwroot/`），可部署到任意静态托管（Nginx、CDN、GitHub Pages、Cloudflare Pages、OSS、S3……）。

> **状态**：在线版已迁移到 Cloudflare Pages 项目 `seatflow-online`（Direct Upload，生产分支 `main`）。
> 首次 production 部署于 2026-12-27 通过 `workflow_dispatch` 成功，同日完成域名切换：
> `https://online.seatflow.work` 已绑定 Pages 自定义域并由 Pages 承载；旧 `online_worktable` Worker +
> OSS `online_worktable/` + KV `current` 保留 30 天冷备（见「切换与冷备」）。固定别名
> `seatflow-online.pages.dev` 的 Bulk Redirect 尚未配置。预发布/手动发布不进入发布流水线。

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
> 外部构建平台（其他 CI）同样需要先安装该 workload，
> 参考 `.github/workflows/unit-tests.yml`。

在线版发布流水线已迁移到 `.github/workflows/publish-web.yml`：正式版桌面发布成功后，先预检 Pages 项目，
再构建并部署到 Cloudflare Pages。部署验证仍只打本次随机 `*.pages.dev` URL；生产部署成功后
`online.seatflow.work` 自动跟随最新 production 部署。
构建仍可能产出 `.br` 预压缩副本，但上传前由 `scripts/ci/stage_web_pages.py` 跳过（见「在线版托管」）；
`scripts/tests` 由 `.github/workflows/scripts-tests.yml` 在 `scripts/**`、`wwwroot/**` 或自身工作流变更时运行。

## 部署要求

- **跨源隔离**：默认单线程变体（`WasmEnableThreads=false`）不需要 COOP/COEP；
  多线程变体虽在构建/渲染上可用，但当前 Avalonia 版本下 UI 输入失效，暂不采用
  （见下方「多线程实测」）。若未来重试多线程，则必须携带以下响应头（并启用
  `WasmEnableThreads=true`）：
  ```
  Cross-Origin-Opener-Policy: same-origin
  Cross-Origin-Embedder-Policy: require-corp
  ```
- **MIME 类型**：`.wasm` → `application/wasm`（大部分现代服务器默认正确；在线版由
  `wwwroot/_headers` 显式声明，manifest 为 `application/manifest+json`）。`.dat`（.NET 的 ICU
  数据）在 Pages 上声明为 `application/wasm`，以命中 Cloudflare 自动压缩白名单（浏览器按二进制
  读取，不解析该 MIME）
- **CSP**：若启用 Content-Security-Policy，需允许 `wasm-eval`（或 `unsafe-eval`）
- **压缩**：`.NET` 发布产物可能自带 `.br/.gz` 副本（参考 `wwwroot/*.br|*.gz`）。**Cloudflare Pages
  在线版不上传预压缩副本**：暂存时跳过 `.br`/`.gz`/`.map`，由 Cloudflare 自动压缩（含
  `application/wasm`）。`.dat` 的默认 `application/octet-stream` 不在自动压缩白名单内，因此
  `_headers` 将其声明为 `application/wasm`；冒烟会检查 `.dat` 是否实际压缩。本地静态服务器仍可自行启用 Brotli，初始下载可减 60-70%
  （当前产物 ≈ 47MB 原始 / ≈ 18MB 压缩后）
- **Pages 限制**：Direct Upload 单次最多 20,000 个文件、单文件 ≤ 25 MiB；暂存脚本前置校验，
  超限即失败。`_framework` 下 `.wasm`/`.dat` 必须带 10 位内容指纹（immutable 缓存依赖文件名，
  由脚本校验）
- **响应头与 404**：`wwwroot/_headers` 统一 noindex、nosniff、`X-Frame-Options: DENY` 与 no-cache，
  并显式声明 wasm/manifest/`.dat` 的 MIME；移除 Pages 默认 `Access-Control-Allow-Origin`
  （与旧 Worker 静态响应一致），`_framework` 下带指纹的 `.wasm`/`.dat` 为 immutable；顶层 `404.html` 关闭 Pages 的 SPA 回退，
  缺失路径/资源返回 404 而非 200 的 HTML，页内「返回首页」指向 `/`（嵌套缺失路径也回站点根）；
  `robots.txt` 为 `Disallow: /`。Pages 会把
  `/index.html` 308 重定向到 `/`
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

当前架构（2026-12-27 切域后）：

```
浏览器 → https://online.seatflow.work（Cloudflare Pages 项目 seatflow-online，Direct Upload）
           ├─ 生产分支 main；每次正式版发布产生一个 production 部署
           ├─ 静态文件由 Pages 边缘提供，Cloudflare 自动压缩（含 application/wasm 与按 wasm 声明的 .dat）
           ├─ 自定义域 online.seatflow.work（已绑定；DNS 为代理 CNAME → seatflow-online.pages.dev）
           └─ 固定别名 seatflow-online.pages.dev（待配置 Bulk Redirect 301 到自定义域）
```

- **架构边界**：只迁移在线 WASM 分发。官网项目 `seatflow-web`（GitHub 集成的 apex 站点）不动；
  桌面自动更新仍走 `download.seatflow.work` → `oss-proxy` → OSS，`oss-proxy` / `installer-proxy`
  与桌面分发不改。切域后在线版不再经过 Worker、KV 或 OSS；旧链路仅保留 30 天冷备。
- **发布条件**：仅正式版（`version.json` 不含 `-`）。`release.yml → publish.yml` 成功后，
  `publish-web.yml` 自动接力；保留稳定版门禁与 `workflow_dispatch` 手动补发/重试，
  `workflow_dispatch` 由 gate 限制只允许 `main`，不新增 PR 预览部署。
- **凭据**：专用 `CF_PAGES_API_TOKEN` 是 GitHub Environment `PAGES` 的**环境级** secret
  （权限只需 `Cloudflare Pages: Edit`）；`CF_ACCOUNT_ID` 仍是**仓库级** secret（仓库级不含 Pages token）。
  `PAGES` 环境仅允许 `main`，`workflow_dispatch` 也只允许 `main`。若把 Pages token 放到仓库级
  也能运行，但会失去 `PAGES` 环境的分支保护（main-only 保护主要作用于环境级 secret）。
  旧的 `CF_API_TOKEN` 仍用于 Workers/KV（含迁移冷备），**不扩权给 Pages**，Pages 部署不使用旧 token。
- **项目预检**：工作流在构建之前运行 `scripts/ci/verify_pages_project.py`，通过 Cloudflare API 校验 Pages 项目 `seatflow-online` 存在、为
  **Direct Upload**（非 GitHub 集成项目，`source` 为空）、生产分支为 `main`，不满足即失败。
  支持 `vars.CF_API_BASE`（裸域名或带 `/client/v4` 的完整基址，工作流会归一化），并把归一化后的
  基址传给 Wrangler 的 `CLOUDFLARE_API_BASE_URL`，预检与部署指向同一环境。
- **构建与暂存**：预检通过后，`publish-web.yml` 构建 `SeatFlow.Browser`（必须 `wasm-tools`，否则原生库不链接、
  部署白屏）；构建完成后，Node 24 下执行 `npm ci --prefix scripts/ci/pages-deploy` 安装由
  `package-lock.json` 锁定的 Wrangler，再用 `scripts/ci/stage_web_pages.py` 把 `web-out/wwwroot` 暂存到 `web-pages`：
  跳过 `.br`/`.gz`/`.map`，校验 20,000 文件与 25 MiB 单文件上限、必需文件（`index.html`、`sw.js`、
  `manifest.webmanifest`、`404.html`、`robots.txt`、`_headers`、`_framework/dotnet.js`）以及
  `_framework` 下 `.wasm`/`.dat` 的 10 位内容指纹。`--clean` 仅清理本脚本写入同级
  `.<name>.seatflow-stage` 归属标记的旧输出；校验或复制失败保留旧输出。构建仍可能生成 `.br`，但不上传。
- **部署**（Node 24，Wrangler Direct Upload）：使用上一步已安装、由 `package-lock.json` 锁定的 Wrangler。设置
  `WRANGLER_OUTPUT_FILE_PATH=/tmp/seatflow-pages-deploy.jsonl` 后执行

  ```bash
  scripts/ci/pages-deploy/node_modules/.bin/wrangler pages deploy web-pages \
    --project-name seatflow-online --branch main \
    --commit-dirty=true --commit-hash "$COMMIT_SHA"
  ```

  部署后的步骤由 `scripts/ci/resolve_pages_deployment.py` 从该 JSONL 的最后一条 `pages-deploy-detailed` 记录读取 `url`/`deployment_id`，
  校验 `environment=production`、`production_branch=main`、`pages_project=seatflow-online`，
  记录带 `commit_hash` 时还要与本次 CI commit 一致。**不再通过 Pages API 轮询或比较部署 ID**，
  也不再把 `canonical_deployment` 当回滚基线（避免回滚后误认旧部署）。
- **冒烟**：用上一步解析出的本次 **production** 部署随机 URL
  （`<id>.seatflow-online.pages.dev`）调用
  `scripts/ci/verify_web_pages.py --base-url "$DEPLOYMENT_URL" --build-dir web-pages`，
  检查 `/`（含 X-Frame-Options 与 nosniff）、`/sw.js`、`/_framework/dotnet.js`、manifest、wasm 与 `.dat` 的 MIME 与压缩、缺失路径 404、
  `.br` 404、robots，以及 no-cache / immutable / noindex 等响应头。根路径在
  `--wait-seconds`（默认 90s）内对 404 / 5xx / 连接错误重试；403/429 仅在**尚无真实失败项**时
  视为 Cloudflare 对 runner 的挑战、告警并跳过（退出 0），挑战前已有失败项时仍判失败。
  **不走自定义域**：
  Cloudflare Bot 管理曾让 GitHub Runner 的请求返回 403；也不用固定别名 `seatflow-online.pages.dev`，
  它待配置账户级 Bulk Redirect（精确参数见「切换与冷备」），且 `pages.dev`
  不在后端 CORS 允许列表内，不能作为生产入口。
- **缓存、索引与 404**：`_headers` 对全站设 noindex/nosniff/`X-Frame-Options: DENY`/no-cache，
  对 `/*.wasm` 显式声明 `application/wasm`、对 `.dat` 声明 `application/wasm`
  （触发自动压缩）、对 manifest 声明 `application/manifest+json`、对 `_framework/*.wasm|dat`
  设 1 年 immutable，并移除 Pages 默认的 `Access-Control-Allow-Origin`（与旧 Worker 静态响应一致）；
  `robots.txt` 为 `Disallow: /` 并与 `X-Robots-Tag` 双重防收录。顶层
  `404.html` 关闭 Pages 的 SPA 回退，缺失资源返回 404（避免 200 HTML 污染 SW 的版本探测），
  页内「返回首页」指向 `/`（嵌套缺失路径也回站点根）。
  Pages 会把 `/index.html` 308 重定向到 `/`。
- **区域级覆盖（自定义域）**：`online.seatflow.work` 走 `seatflow.work` 区域，区域设置会叠加在 Pages 响应上。
  2026-12-27 实测：区域级 Managed Transform `Add security headers` 会把自定义域的
  `X-Frame-Options` 覆盖为 `SAMEORIGIN`、`Referrer-Policy` 为 `same-origin`；区域 Browser Cache TTL
  （57600s）会把未带指纹的 JS（`sw.js`、`main.js`、`_framework/dotnet.js`）改写为
  `Cache-Control: max-age=57600`。`*.pages.dev` 上仍为 `_headers` 的 `DENY` / `no-cache`；
  `.dat` 的 `immutable` 与 Brotli 压缩在自定义域也生效。若需自定义域与 Pages 头完全一致，需调整
  区域级托管变换/浏览器缓存（会影响全 zone）或增加按 host 规则，须单独评估。
- **回滚**：在 Cloudflare Dashboard / API 回滚 Pages 生产部署（保留最近 100 个、30 天内）。
  工作流不会自动回滚；单一 Failure hint 按步骤 outcome 区分「部署步骤失败」「部署步骤成功但未确认
  production 部署」「已确认 production 部署后解析/冒烟失败」与「部署前步骤失败」四类，并注明
  首次部署没有上一版本可回滚。
  旧 OSS/KV 发布路径已删除，不再提供 `--switch-only` 回滚命令。
- **发布排障**：

  | 现象 | 原因 |
  |------|------|
  | 部署后白屏 / `SkiaSharp.SKImageInfo` | 构建缺少 wasm-tools（`dotnet.native.*.wasm` < 5MB，workflow 已前置校验） |
  | `.wasm` 返回 `application/octet-stream` | `_headers` 未部署/未生效（应显式 `application/wasm`） |
  | `.dat` 未压缩 | `_headers` 未把 `_framework/*.dat` 声明为 `application/wasm`（Cloudflare 自动压缩不含 `application/octet-stream`）；冒烟会检查 `.dat` 压缩 |
  | 缺失路径返回 200 HTML 而不是 404 | 顶层 `404.html` 缺失或被覆盖，Pages 的 SPA 回退重新生效 |
  | `/index.html` 返回 308 | Pages 的正常行为：入口应访问 `/`；SW 的导航回退已改用根键 `./` |
  | 部署后仍显示旧版 | 检查 `--branch main` 是否落在生产部署、自定义域是否指向该 Pages 项目；再清 SW 缓存 |
  | 预检失败：项目不是 Direct Upload | Pages 项目必须为 Direct Upload（`source` 为空），不能是 GitHub 集成项目 |
  | 预检失败：production branch 非 `main` | 用 Cloudflare API PATCH 把 Direct Upload 项目的 `production_branch` 改为 `main`（Dashboard 不提供该设置）；`PAGES` 环境与 `workflow_dispatch` 也只允许 `main` |
  | 部署 URL 解析失败 | 查看 Wrangler JSONL 是否含 `pages-deploy-detailed`，且记录为 `production` / `main` / `seatflow-online`；带 `commit_hash` 时必须等于本次 CI commit |
  | 冒烟请求返回 403/429 | Cloudflare Bot 管理对 runner 的挑战；必须用本次随机部署 URL、不要用自定义域；脚本仅在尚无真实失败项时告警并跳过，已有失败项仍非零 |
  | 部署失败（文件数/单文件超限） | `stage_web_pages.py` 前置校验拦截：Pages 上限 20,000 文件 / 25 MiB |

## 切换与冷备（2026-12-27 已切域，Bulk Redirect 待配置）

迁移只切换在线 WASM 分发；**已切换完成**：`online.seatflow.work` 由 Pages 承载，旧 Worker/KV/OSS
保留 30 天冷备。域名与后端 CORS 均不变（origin 未变，后端已经允许；`pages.dev` 不在 CORS 允许列表内，
只用于部署验证/回滚，不作生产入口）。不要改 `api.seatflow.work`、`download.seatflow.work` 等 DNS。

> 2026-12-27 执行结果：先为 Pages 项目预挂自定义域，再删除旧 Worker `online_worktable`
> 的 `online.seatflow.work` 自定义域（保留 `dl.seatflow.work`；只读 AAAA `100::` 随绑定自动清除），随后创建
> 代理 CNAME `online.seatflow.work` → `seatflow-online.pages.dev`；约 30 秒后根路径恢复 200，80 秒后 Pages
> 自定义域验证为 active。Pages API 添加自定义域不会自动创建 CNAME。旧 Worker 脚本未删除，
> `CF_WORKER_SCRIPT` 未改。HTTP 冒烟通过（根 200、Pages 内容、`.dat` 为 `application/wasm` + `br`、
> 缺失路径 404、API CORS 预检 204）；PWA 真实浏览器人工清单尚未执行。
> **待办**：固定别名 `seatflow-online.pages.dev` 仍直接返回 200，尚未配置 Bulk Redirect；当前部署令牌
> 缺少账户级 `Bulk URL Redirects: Edit` 与 `Account Filter Lists: Edit` 权限。

1. Cloudflare Pages 项目 `seatflow-online`（Direct Upload，生产分支 `main`）已创建，首次
   production 部署已于 2026-12-27 通过 `workflow_dispatch` 成功；后续每次部署同样确认项目预检、
   构建、随机 `*.pages.dev` URL 与 `verify_web_pages.py` 冒烟全部通过。
2. 验证后暂停正式版发布，准备切换域名。
3. **自定义域与 DNS**：在 Dashboard 或 API 移除旧 Worker `online_worktable` 的
   `online.seatflow.work` 自定义域（不要动 `dl.seatflow.work`）。随后检查 `online.seatflow.work`
   的 DNS：旧绑定创建的只读 AAAA `100::` 记录会随自定义域删除自动清除；若残留且可编辑则删除，
   无法删除时走 Cloudflare Support。在 Pages 项目 `seatflow-online` 的 Custom domains 中添加
   `online.seatflow.work`，等待证书/验证变为 active。**API 添加自定义域不会自动创建 CNAME**
   （Dashboard 流程才会）：需创建代理 CNAME `online.seatflow.work` → `seatflow-online.pages.dev`。
   2026-12-27 实际顺序是先给 Pages 预挂自定义域、再删除旧 Worker 自定义域、最后创建 CNAME；
   切换约 30 秒后恢复 200，80 秒后 Pages 验证 active。**已完成**。
4. **固定别名 Bulk Redirect（精确参数，2026-12-27 待配置）**：切域验证通过后（见下方 PWA 人工验收清单），为固定别名
   `seatflow-online.pages.dev` 创建账户级 Bulk Redirect：
   - Source：`seatflow-online.pages.dev`
   - Target：`https://online.seatflow.work`
   - Status code：`301`
   - 勾选 **Preserve query string**、**Subpath matching**、**Preserve path suffix**
   - **Include subdomains 必须关闭**：否则 `<short_id>.seatflow-online.pages.dev` 这类本次部署
     URL 也会被 301 到自定义域，后续 CI 冒烟（只打本次随机部署 URL）会失败。这是对 Cloudflare
     Pages 官方 Bulk Redirect 指南的例外（指南中的 Include subdomains 在此必须保持关闭）。
   **尚未配置**：当前部署令牌缺少账户级 `Bulk URL Redirects: Edit` 与 `Account Filter Lists: Edit`
   权限；`seatflow-online.pages.dev` 目前仍直接 200。需补配，或由 Dashboard 手工创建账户级
   Bulk Redirect List + 规则。
5. **冷备与公开入口检查**：
   - 切换后 30 天内保留旧 `online_worktable` Worker、KV namespace 与 OSS `online_worktable/`
     对象；期间 `worker-secret-sync` 的 `CF_WORKER_SCRIPT` 仍包含 `online_worktable`
     （当前为 `oss-proxy,online_worktable,installer-proxy`），但不再发布新版本。
   - 切域前已复核旧 Worker 的 `workers.dev` 与 previews 均已关闭（2026-12-27 只读 API 已确认，
     操作前已记录）；移除自定义域后即无公开入口。
   - 冷备期紧急切回（仅限 30 天内、旧 Worker/KV/OSS 尚未删除时）：在 Dashboard 移除 Pages 的
     `online.seatflow.work` 自定义域 → 把该自定义域挂回旧 `online_worktable` Worker →
     等待证书/路由恢复（必要时重新签发）→ 确认旧 KV namespace 仍指向最后可用版本、OSS
     `online_worktable/` 前缀与 Worker 的 OSS 密钥同步仍在（`CF_WORKER_SCRIPT` 含
     `online_worktable`）。同一主机名一次只应挂在一个项目上，切回前确认 Pages 已无该自定义域。
   - 30 天后清理：把 `CF_WORKER_SCRIPT` 改为 `oss-proxy,installer-proxy`（保留 `installer-proxy`，
     不是只留 `oss-proxy`），然后删除旧 Worker、KV、OSS `online_worktable/` 对象与遗留证书。
     超过冷备期后旧链路不可用，只能依赖 Pages 内部回滚（保留最近 100 个、30 天内）。

### PWA 人工验收清单（切域后、旧 Worker 仍在冷备期内）

> 2026-12-27 切域后仅完成了 HTTP 层冒烟，以下真实浏览器项目仍待人工逐项确认。

- [ ] 干净浏览器（新 profile / 无痕窗口）在线打开 `https://online.seatflow.work` 一次，确认应用正常启动；DevTools → Application：Service Workers 为 activated、Manifest 可解析，图标 192 / 512 / maskable-512 / apple-touch-180 均 200。
- [ ] 安装 PWA 并从独立窗口启动，确认 `display: standalone` 与 `start_url` / `scope` 生效。
- [ ] 断网启动：装好且在线启动过一次后切到 Offline（或断网）再打开，能进入主界面；`sf-shell-v1` 的根键 `'./'` 内容是真正的启动页（不是 308 或 404 响应）。
- [ ] 旧 Worker 下发 SW 的升级路径：用切换前访问过旧站、仍缓存旧 `sw.js` 的浏览器 profile 打开自定义域，DevTools → Application → Service Workers 点击 Update（或等一次导航触发检查）；确认新 `sw.js` 接管后导航回退键为 `'./'`，旧的 `./index.html` 条目即使仍在缓存也不再被读取。
- [ ] `/index.html` 308：地址栏访问 `/index.html` 被 308 到 `/`；该重定向响应不会被写进根键缓存，离线回退仍是启动页。
- [ ] 根键写入范围：只有作用域根路径（根部署为 `/`）的未重定向 200 HTML 才写根键；其它路径不写入（Node 测试覆盖 308、根路径重定向、非根 HTML 与子路径作用域根）。
- [ ] 缺失路径 404：访问不存在的路径（如 `/__missing__`）与缺失资源（如 `/_framework/dotnet.js.br`）返回 404（不是 200 HTML）；404 页「返回首页」指向 `/`，嵌套缺失路径也回站点根。
- [ ] 自定义域上的 API / CORS：在线启动计数等后端请求以 `online.seatflow.work` origin 正常工作（后端已允许该 origin），不依赖 `pages.dev`。
- [ ] 新部署后的 SW 版本清理：下一次正式版部署后，刷新站点并再导航一次，确认版本摘要变化触发 `sf-assets-v1` 清理并能重新拉取新指纹资源；缓存名仍为 `sf-shell-v1` / `sf-assets-v1`。

## PWA 与离线缓存

Web 版是一个可安装的 PWA：浏览器地址栏/菜单点「安装」后以独立窗口（`display: standalone`）运行，
**在线访问过一次之后断网仍能启动**（数据本就在 IndexedDB 里，不依赖网络）。
切域后的完整人工验收步骤见「切换与冷备」的 **PWA 人工验收清单**。

| 文件 | 作用 |
|---|---|
| `wwwroot/manifest.webmanifest` | 名称、图标、`display: standalone`、`start_url`/`scope` = `./`（相对路径，子路径部署同样成立） |
| `wwwroot/sw.js` | Service Worker，作用域 = 脚本所在目录；导航回退使用根键 `./` |
| `wwwroot/icons/*.png` | 192 / 512 / maskable-512 / apple-touch-180（由 `Assets/SF_icon_mini_background.png` 派生） |
| `main.js` | `window.load` 后注册 `./sw.js`；启动后把本次实际加载过的资源 `postMessage` 给 SW 预热缓存；注册/预热失败只 warn，不影响启动 |
| `index.html` | 15s 兜底：一直没有进度回调（模块或运行时资源加载失败）时把加载页切到错误态，避免永远停在 0% |
| `wwwroot/_headers`、`404.html`、`robots.txt` | Pages 响应头、关闭 SPA 回退的 404 页与 `Disallow: /`（见「部署要求」）；**不进入 SW 入口列表**，也不在 `SHELL_ASSETS` 预缓存 |

请求分流（只处理同源 GET，跨源与 Range 请求完全放行）：

| 请求 | 策略 |
|---|---|
| 导航（`mode === 'navigate'`） | network-first，失败回退缓存的根键 `./`（最新启动页）；只缓存作用域根路径且未重定向的导航响应 |
| 入口：`index.html`、`app.css`、`main.js`、`manifest.webmanifest`、`sw.js`、`_framework/dotnet.js`（**版本清单内嵌于此**）、`_framework/dotnet.boot.js`、`_framework/blazor.boot.json` | network-first（这些不带内容指纹，cache-first 会把用户钉在旧运行时） |
| 带指纹资源：文件名匹配 `\.[a-z0-9]{10}\.(wasm\|js\|dat)$` | cache-first（同名即同内容）。**卫星资源也带指纹**（`_framework/en-US/…resources.xxx.wasm`），因此同样 cache-first；`ENTRY_DIR_MARKERS`（`_framework/en-US/`、`_content/`）只是「某天不再带指纹」时的兜底 |
| `_content/Avalonia.Browser/*.js` | network-first（无指纹） |
| 其它同源静态（图标、字体等） | 先回缓存、后台更新 |

> **Pages 的 `/index.html` 重定向**：Cloudflare Pages 会把 `/index.html` 308 重定向到 `/`。
> 导航回退因此改用根键 `'./'`，且只在 `response.redirected === false` 且导航路径为作用域根（根部署为 `/`）时写入缓存——否则
> 重定向响应会占住根键，离线回退拿到的不是真正的启动页。`SHELL_ASSETS` 的**启动页条目**只保留
> `'./'`，不再列 `'./index.html'`（其余入口脚本、图标仍保留）；入口匹配仍保留 `/index.html`
> （访问该路径时走网络并由 Pages 重定向）。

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
> **探测会排除 HTML 兜底页**：CDN/静态托管/SPA 常把「未知路径」回成 200 的 HTML 页，若拿它算摘要，
> 版本信号会失真（内容恒定 ⇒ 新版本永不清理；内容变动 ⇒ 误清缓存）。因此 `fetchVersionDescriptor`
> 校验 `content-type`（`text/html` / `application/xhtml+xml` 直接跳过），再按首字节兜底
> （去掉 BOM 与前导空白后是 `<` 即视为 HTML），并拒绝 0 字节或 >8 MB 的异常响应。
> 被跳过时只 warn 一次（`descriptorWarned`），不会刷屏。Pages 上顶层 `404.html` 已让未知路径
> 返回 404，探测逻辑仍保留作为其它托管布局的兜底。

更新是静默的（`skipWaiting` + 立即接管），不打断当前会话，用户下次打开即新版本。
Service Worker 自身与 manifest 必须可重校验：`/sw.js`、`/manifest.webmanifest` 的响应头应为
`Cache-Control: no-cache`（`_headers` 已对全站设置；浏览器对 SW 脚本自身有 24h 上限兜底，但仍会明显滞后），可用
`curl -I https://online.seatflow.work/sw.js | grep -i cache-control` 核对。**注意**：2026-12-27 实测区域级
Browser Cache TTL（57600s）会把自定义域上的 `/sw.js` 等 JS 改写为 `Cache-Control: max-age=57600`
（`*.pages.dev` 上仍为 `no-cache`）；详见上文「区域级覆盖（自定义域）」。

> **Avalonia 自带 SW 已显式关闭**：`StartBrowserAppAsync("out", new BrowserPlatformOptions { RegisterAvaloniaServiceWorker = false })`。
> 12.2.1 的该选项默认即为 `false`，显式写出是为了防止升级后默认值变化，让 `avalonia-sw.js`
> （仅「流式保存」回退，而 SeatFlow 的保存走自写 `js/files.js`）抢走同一根作用域。
> 选项必须从这个重载传入：`AppBuilder.With(...)` 会替换浏览器初始化准备好的选项实例。

排障：

| 现象 | 先查什么 |
|---|---|
| 装不上 / 无安装入口 | manifest 是否可解析（DevTools → Application → Manifest）；四个图标（192 / 512 / maskable-512 / apple-touch-180）是否 200；页面是否 HTTPS |
| 更新后仍是旧版 | `_framework/dotnet.js` 是否被中间层缓存（应为 no-cache）；DevTools → Application → Service Workers 点 Update |
| 离线白屏 | Application → Cache Storage 是否只剩 shell（说明资产没缓存成功）；Network 面板看 `_framework/**` 是否 `(ServiceWorker)`；Console 看预热是否报错 |
| 离线回退到 404/重定向页 | `sf-shell-v1` 的根键 `./` 内容是否为真正的启动页（而非 308 响应/404 页）；清掉旧 SW 后在线访问一次重建缓存 |
| 地址栏访问 `/index.html` 被跳转 | Pages 把 `/index.html` 308 到 `/`，属正常行为；入口统一使用 `/` |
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
