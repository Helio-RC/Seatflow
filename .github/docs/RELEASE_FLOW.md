# SeatFlow CI / 发布流水线说明

本项目发布已迁移至 GitHub Actions：自动发布由 `version.json` 驱动，手动发布通过
`workflow_dispatch` 触发；增量更新包（delta）、Worker 密钥轮换均由 CI 管理。

## 工作流一览

| 工作流 | 触发 | 职责 |
|--------|------|------|
| `release.yml` | push `version.json`（自动）/ workflow_dispatch（手动） | **仅构建**：预检 → 4 RID（win-x64 / linux-x64 / osx-x64 / osx-arm64）并行。稳定版：OSS 同步打包历史 → vpk 打包（delta），预发布：拉最新 full；暂存 artifacts（`retention-days: 3`） |
| `publish.yml` | workflow_run（release.yml 成功且 push 触发，自动）/ workflow_dispatch（手动） | **仅发布**：下载 artifacts → 版本校验 → OSS 上传（仅自动）→ GitHub Release（自动 latest / 手动永远 pre-release） |
| `publish-web.yml` | workflow_run（publish.yml 成功且为 push 自动链路，仅正式版）/ workflow_dispatch（仅 `main`） | **在线版发布（仅正式版）**：`verify_pages_project.py` 预检 Pages 项目（必须 Direct Upload + production branch `main`）→ WASM 构建 → `npm ci` 安装锁定的 Wrangler → `stage_web_pages.py` 暂存校验（跳过 `.br/.gz/.map`；`.dat` 由 `_headers` 声明为 `application/wasm` 触发自动压缩）→ Direct Upload 到 `seatflow-online` → `resolve_pages_deployment.py` 从 Wrangler JSONL 解析本次 production 部署 URL → `verify_web_pages.py` 冒烟 |
| `scripts-tests.yml` | push/pull_request（`scripts/**`、`wwwroot/**` 或自身工作流变更） | 运行 `scripts/tests` 全部 pytest 用例（覆盖 Pages 暂存/冒烟/项目预检/JSONL 解析等脚本）、`sw.js` 导航缓存 Node 测试与 `_headers`/404 静态约束测试；无缓存 |
| `unit-tests.yml` | push/pull_request（代码变更） | 构建 + 分层单元测试（无缓存，直接 restore） |
| `actionlint.yml` | push/pull_request（`.github/workflows/**` 变更） | 校验工作流 YAML（钉版 actionlint 1.7.7 + SHA256） |
| `codeql.yml` | pull_request（改动 `src/**`、`*.csproj`、`*.slnx`、`global.json`）/ 每周一 03:00 UTC / 手动 | CodeQL **advanced setup**：仅 C#，`build-mode: manual` 构建桌面壳后分析（取代 GitHub 托管 default setup，见第七节） |
| `worker-secret-sync.yml` | 每周一 03:00 UTC / 手动 | 将 OSS 密钥同步到 Cloudflare Worker（secrets-bulk）；切换后 30 天冷备期内仍包含 `online_worktable`，清理后为 `oss-proxy,installer-proxy` |

> 构建与发布完全解耦：构建失败不会产生任何 Release；发布可独立重跑（手动指定
> `release.yml` 的 `run_id`），不受构建矩阵影响。

## 一、自动发布（latest）

1. 修改根目录 `version.json` 的 `version` 字段（如 `2.0.0` → `2.0.1`），建议使用
   `python3 scripts/version.py bump-app patch --force` 统一管理
2. 同步更新 `RELEASE.md` 发布说明（GitHub Release body 直接读取该文件）与
   `CHANGELOG.md`
3. 提交并合并到 `main` → `release.yml` 因 `version.json` 变更自动触发：
   - 预检：该 tag 不存在，且版本号必须大于当前最新 release，否则中止（失败不触发构建）
   - 并行构建 4 个平台：win-x64（Setup.exe）/ linux-x64（AppImage）/
     osx-x64 + osx-arm64（.dmg），同时生成增量更新包（`-delta.nupkg`）
4. 构建成功后 `publish.yml`（workflow_run）自动接力：
   - 上传 OSS（安装包 → `releases/{version}/`，更新包 → `updates/`，索引 → `releases/releases.json`）
   - 创建 GitHub Release（**latest**，非 pre-release）

> `RELEASE.md` 是 GitHub Release body 的唯一来源；其中「在线版」一节的旧 OSS/KV 描述已同步为
> Cloudflare Pages 口径。下次发版前仍需更新版本号与本次功能说明。

## 二、手动发布（pre-release，不传 OSS）

1. 进入 GitHub 仓库 → **Actions → Release SeatFlow（构建）→ Run workflow**，填写参数：
   - `version`（必填）：发布版本号，**仅用于本次构建与 tag**，不写回 `version.json`
   - `suffix`（可选）：如 `beta.1`、`rc`，最终版本为 `{version}-{suffix}`
2. 构建成功（artifacts 已上传）后 → **Actions → Publish SeatFlow（发布）→ Run workflow**：
   - `run_id`（可选）：本次 `release.yml` 构建运行的 ID，留空默认取最近成功的手动构建
   - `version`（必填）：与构建时一致
   - `suffix`（可选）：与构建时一致
3. 手动发布固定为 **pre-release**，且**不执行 OSS 上传**（仅 GitHub Release）
4. 同样受预检约束：tag 不得已存在、版本必须大于当前最新 release

> 构建与发布分离：构建结束只是产出 artifacts；是否发布、发布成 latest 还是
> pre-release 由 `publish.yml` 单独决定（自动路径仅 push 构建后接 latest）。

## 三、在线版（Web/WASM）发布

仅正式版：`version.json`（不含 `-`）变更触发 `release.yml`，其成功后的 `publish.yml`
再成功后，`publish-web.yml` 自动接力；`workflow_dispatch` 手动补发/重试由 gate 限制只允许
`main`，不新增 PR 预览部署。

在线版发布流水线已迁到 Cloudflare Pages 项目 `seatflow-online`（Direct Upload，生产分支
`main`）。首次 production 部署已于 2026-12-27 通过 `workflow_dispatch` 成功，同日完成域名切换：
`https://online.seatflow.work` 已由 Pages 承载，旧 `online_worktable` Worker + OSS + KV 仅保留 30 天冷备；
Pages 部署验证仍只用本次随机 `*.pages.dev` URL。固定别名 Bulk Redirect 尚未配置。官网项目
`seatflow-web`（GitHub 集成的 apex 站点）不动。

1. 预检 Pages 项目（`scripts/ci/verify_pages_project.py`，在构建之前）：必须存在、为
   **Direct Upload**（`source` 为空，非 GitHub 集成项目）、production branch 为 `main`，
   否则中止。支持 `vars.CF_API_BASE`（裸域名或 `/client/v4` 完整基址，工作流会归一化），
   归一化后的基址同时传给 Wrangler 的 `CLOUDFLARE_API_BASE_URL`。凭据：
   `CF_PAGES_API_TOKEN` 是 GitHub Environment `PAGES` 的**环境级** secret（权限只需
   `Cloudflare Pages: Edit`），`CF_ACCOUNT_ID` 仍是**仓库级** secret；`PAGES` 环境只允许
   `main`。旧的 `CF_API_TOKEN` 仍用于 Workers/KV（含迁移冷备），不扩权给 Pages。
2. 构建 `src/SeatFlow.Browser`（必须 `wasm-tools`，否则原生库不链接、部署白屏）。构建仍可能
   生成 `.br`/`.gz` 预压缩副本，但不上传：Cloudflare 会自动压缩（含 `application/wasm`；
   `.dat` 在 `_headers` 中声明为 `application/wasm` 以命中压缩白名单）
3. Node 24 下执行 `npm ci --prefix scripts/ci/pages-deploy`（`package-lock.json` 固定 Wrangler
   4.177.0 与依赖完整性；`package.json` 用 `overrides.ws = 8.23.4` 覆盖 miniflare 锁定的
   `ws 8.23.1`，修复 4 个高危 DoS 告警），随后
   `scripts/ci/stage_web_pages.py --wwwroot web-out/wwwroot --out web-pages --clean` 暂存上传目录：
   跳过 `.br`/`.gz`/`.map`，校验必需文件（`index.html`、`sw.js`、`manifest.webmanifest`、
   `404.html`、`robots.txt`、`_headers`、`_framework/dotnet.js`）、Pages 限制（20,000 文件 /
   单文件 25 MiB）与 `_framework` 下 `.wasm`/`.dat` 的 10 位内容指纹；`--clean` 仅清理本脚本
   写入同级归属标记的旧输出
4. 部署：设置 `WRANGLER_OUTPUT_FILE_PATH=/tmp/seatflow-pages-deploy.jsonl` 并执行：

   ```bash
   scripts/ci/pages-deploy/node_modules/.bin/wrangler pages deploy web-pages \
     --project-name seatflow-online --branch main \
     --commit-dirty=true --commit-hash "$COMMIT_SHA"
   ```

5. 部署后的步骤由 `scripts/ci/resolve_pages_deployment.py` 从该 JSONL 的最后一条
   `pages-deploy-detailed` 记录读取 `url`/`deployment_id`，校验 `environment=production`、
   `production_branch=main`、`pages_project=seatflow-online`，记录带 `commit_hash` 时还要与
   本次 CI commit 一致。**不再通过 Pages API 轮询或比较部署 ID**，也不再把
   `canonical_deployment` 当回滚基线（避免回滚后误认旧部署）
6. 冒烟：用上一步解析出的本次 **production** 部署随机 URL
   （`<id>.seatflow-online.pages.dev`），调用
   `scripts/ci/verify_web_pages.py --base-url "$DEPLOYMENT_URL" --build-dir web-pages`，检查
   `/`（含 X-Frame-Options 与 nosniff）、`/sw.js`、`/_framework/dotnet.js`、manifest、wasm 与
   `.dat` 的 MIME 与压缩、缺失路径 404、`.br` 404、robots，以及 no-cache / immutable / noindex
   等响应头。脚本在 `--wait-seconds`（默认 90s）内对根路径的 404 / 5xx / 连接错误重试；
   403/429 仅在**尚无真实失败项**时按 Cloudflare 对 runner 的挑战告警并跳过（退出 0），
   挑战前已有失败项时仍非零退出

**不走自定义域也不打固定别名**：Cloudflare Bot 管理会对 GitHub Runner 访问自定义域返回
403（2026-10-03 run `37106347120` 全程 403），所以冒烟只打本次部署 URL；固定别名
`seatflow-online.pages.dev` 待配置账户级 Bulk Redirect：Source
`seatflow-online.pages.dev`、Target `https://online.seatflow.work`、301，勾选
Preserve query string + Subpath matching + Preserve path suffix，**Include subdomains 必须
关闭**（否则 `<short_id>.seatflow-online.pages.dev` 部署 URL 也会被 301，CI 冒烟失败；这是
Cloudflare Pages 官方 Bulk Redirect 指南的例外）。`pages.dev` 不在后端 CORS 允许列表内，
不能作为生产入口。

旧 Worker `online_worktable` + OSS `online_worktable/` + KV `current` 的发布链路整体废弃
（上传、完整性校验、KV 切换、旧版本清理、`.br` 校验均不再执行）。`scripts/ci/upload_web_oss.py`
已删除；桌面自动更新（`download.seatflow.work` → `oss-proxy` → OSS）、`oss-proxy` /
`installer-proxy` 与桌面分发均不动。在线版已切到 Pages；旧链路仅保留 30 天冷备。

回滚：在 Cloudflare Dashboard / API 回滚 Pages 生产部署（保留最近 100 个、30 天内）；工作流
不会自动回滚。单一 Failure hint 按步骤 outcome 区分「部署步骤失败」「部署步骤成功但未确认
production」「已确认 production 后解析/冒烟失败」与「部署前步骤失败」四类，并注明首次部署没有
上一版本可回滚。旧 OSS/KV 发布路径已删除，不再提供 `--switch-only` 回滚命令。

切换与冷备（2026-12-27 已切域，Bulk Redirect 待配置）：

- 2026-12-27 已切域：Pages 自定义域 `online.seatflow.work` 为 active，DNS 为代理 CNAME →
  `seatflow-online.pages.dev`；旧 Worker `online_worktable` 仅保留 30 天冷备。
- 执行顺序：先给 Pages 项目添加自定义域 → 删除旧 Worker 的 `online.seatflow.work` 自定义域
  （保留 `dl.seatflow.work`；只读 AAAA `100::` 随绑定自动清除）→ 创建代理 CNAME。
  Pages API 添加自定义域不会自动创建 CNAME。
- **待办**：配置固定别名 Bulk Redirect（Source / Target / 301 / Preserve query string +
  Subpath matching / Preserve path suffix，Include subdomains 关闭；详见上文与
  `docs/WebDeployment.md`）。当前部署令牌缺少账户级 `Bulk URL Redirects: Edit` 与
  `Account Filter Lists: Edit` 权限，`seatflow-online.pages.dev` 仍直接 200。
- 切域前已复核旧 Worker 的 `workers.dev` 与 previews 均关闭（只读 API 已确认）；切域后
  在线版发布冒烟仍只打本次随机 `*.pages.dev` URL。
- 冷备期（切域后 30 天）内保留旧 `online_worktable` Worker、KV namespace 与 OSS `online_worktable/`
  对象作为冷备；期间 `worker-secret-sync` 仍同步 `online_worktable` 的 OSS 密钥
  （`CF_WORKER_SCRIPT` 当前为 `oss-proxy,online_worktable,installer-proxy`），但不再发布新版本。
- 冷备期紧急切回：移除 Pages 自定义域 → 把 `online.seatflow.work` 挂回旧 Worker → 处理证书/
  路由 → 确认旧 KV、OSS `online_worktable/` 前缀与密钥同步仍在。
- 30 天后把 `CF_WORKER_SCRIPT` 改为 `oss-proxy,installer-proxy`（保留 `installer-proxy`，
  不是只留 `oss-proxy`），并删除旧 Worker、KV、OSS 对象与遗留证书。完整步骤、紧急切回与
  PWA 人工验收清单见 `docs/WebDeployment.md`「切换与冷备」。

## 四、增量更新包（delta）

稳定版构建在 `vpk pack` 前通过 `scripts/ci/sync_velopack_history.py` 以 OSS 为唯一真源
同步打包历史到 `publish/history`：保留全部历史 delta + 最新 2 个 full，并做双向对账
（下载缺失/大小不符者；删除本地不在保留集的 nupkg——含 OSS 上不存在的未发布版本与超出窗口的旧 full）。`vpk pack --outputDir publish/history`
据此生成 `SeatFlow-{version}-{rid}-delta.nupkg`，并让 `releases.{rid}.json` 携带完整
delta 链（客户端按版本顺序串联，超过 10 跳或 delta 总大小超过 full 时退回全量下载）。

`publish/history` **不使用 `actions/cache`**，每次稳定版构建都由 OSS 全量回填
（见第七节）。同步失败硬失败（不发版）；无缓存不影响正确性，代价是每次多一次
full/delta 下载。

预发布（workflow_dispatch）不参与历史同步，仍由 `scripts/ci/fetch_previous.sh`
（封装 `vpk download http`）拉取最新 full 作为 delta 基础，失败容错跳过。

> 历史注意：2026-09 之前 Worker 对 nupkg 直链返回 403，`fetch_previous` 一直静默失败，
> 因此 OSS 上 1.4.x / 2.0.0 没有任何 delta；链路自 2.1.0 起积累（不回填历史缺口，
> 缺口仅在同步日志中列出）。

## 五、密钥轮换（Worker）

`worker-secret-sync.yml` 每周一 03:00 UTC 自动运行（亦可手动触发），
调用 `scripts/ci/rotate_worker_secrets.py`，将 `OSS_KEY_ID/OSS_KEY_SECRET`
以 Worker 实际读取的绑定名 `OSS_ACCESS_KEY_ID` / `OSS_ACCESS_KEY_SECRET`
下发到 `CF_WORKER_SCRIPT` 列出的 Worker（逗号分隔多个脚本，共用同一把密钥）。当前变量为
`oss-proxy,online_worktable,installer-proxy`：桌面分发的 `oss-proxy` 与 `installer-proxy`
常驻；在线版切换后的 30 天冷备期内保留旧 `online_worktable`（不再发布新版本，只为保留回滚
能力），30 天后改为 `oss-proxy,installer-proxy`（保留 `installer-proxy`，不是只留
`oss-proxy`）。失败自动创建 `ops` 标签 Issue。

## 六、所需 Secrets / Vars 配置

| 名称 | 类型 | 用途 |
|------|------|------|
| `UPDATE_FEED_URL` | var | 预发布 delta 基础（`vpk download http` 更新源）；稳定版已由 OSS 同步取代 |
| `OSS_KEY_ID` / `OSS_KEY_SECRET` | secret | OSS 访问密钥（上传 + Worker 同步源） |
| `OSS_ENDPOINT` / `OSS_BUCKET` | var | OSS 地址（桌面分发、Velopack 历史同步与冷备对象；Worker 回源桶为 `seatflow-download`） |
| `CF_ACCOUNT_ID` | secret（仓库级） | Cloudflare 账户 ID；Workers/KV（旧 token 脚本）与 Pages 发布共用（传给 Wrangler 的 `CLOUDFLARE_ACCOUNT_ID`） |
| `CF_API_TOKEN` | secret（仓库级） | Cloudflare API 访问（Workers/KV，含迁移冷备；Token 需含 `Workers Scripts: Edit` + `Workers KV Storage: Edit`，**不含 Pages 权限**） |
| `CF_PAGES_API_TOKEN` | secret（Environment `PAGES`，环境级） | Cloudflare Pages Direct Upload 专用 Token，权限只需 `Cloudflare Pages: Edit`；供 `publish-web.yml` 的 Pages 预检与部署使用；`PAGES` 环境仅允许 `main` |
| `CF_WORKER_SCRIPT` | var | 承载密钥的 Worker 脚本名，支持逗号分隔多个（当前 `oss-proxy,online_worktable,installer-proxy`；切换后 30 天冷备期保留 `online_worktable`，30 天后改为 `oss-proxy,installer-proxy`） |
| `CF_API_BASE` | var（可选） | Cloudflare API 基址（默认 `https://api.cloudflare.com`；填裸域名或完整 `/client/v4` 基址均可，工作流/脚本会自动补全并归一化 `/client/v4`）。`publish-web.yml` 预检归一化后同时传给 Wrangler 的 `CLOUDFLARE_API_BASE_URL`，`rotate_worker_secrets.py` 同样支持 |
| `VPK_KEY_ID` / `VPK_KEY_FILE` / `VPK_KEY_PASSWORD` | secret（可选） | 代码签名（`--keyId`/`--keyFile`/`--keyPassword`），**任一为空即跳过签名环节**；Windows 用 pfx 证书，macOS 用 p12 |

`release.yml` 的 build job 使用**仓库级** `OSS_KEY_ID/OSS_KEY_SECRET`（secrets）与
`OSS_ENDPOINT/OSS_BUCKET`（vars）做历史同步（不引用 Environment）；`publish.yml`
仍在 Environment `OSS` 中执行上传（该环境 branch policy 仅允许 `main`）；`publish-web.yml`
的 Pages 部署在 Environment `PAGES` 中执行（环境级 `CF_PAGES_API_TOKEN` + 仓库级
`CF_ACCOUNT_ID`）。`PAGES` 环境已设置只允许 `main`；`CF_ACCOUNT_ID` 仍是仓库级 secret，
仓库级不含 Pages token。若把 Pages token 放仓库级也能运行，但会失去 `PAGES` 环境的分支保护
（main-only 保护主要作用于环境级 secret）；`publish-web.yml` 的 `workflow_dispatch` 另由
gate 限制只允许 `main`。预发布不访问 OSS，也不部署在线版。

> Pages 部署不再使用 `online_worktable` KV 命名空间或 OSS 版本目录，也不需要
> `CF_KV_NAMESPACE_ID` 覆盖变量；旧 `upload_web_oss.py` 已删除。切域后旧 Worker 进入冷备，
> 冷备期内仍保留这些资源。

### 签名环节说明

`vpk pack` 步骤仅在以下 secrets **全部非空**时附加签名参数：

```yaml
if [ -n "$VPK_KEY_ID" ]; then ARGS+=(--keyId "$VPK_KEY_ID"); fi
if [ -n "$VPK_KEY_FILE" ]; then ARGS+=(--keyFile "$VPK_KEY_FILE"); fi
if [ -n "$VPK_KEY_PASSWORD" ]; then ARGS+=(--keyPassword "$VPK_KEY_PASSWORD"); fi
```

未配置时产物为未签名包（GitHub 分发可直接安装，Windows 可能出现 SmartScreen 提示）。

### vpk 系统依赖

- **Linux runner**（win-x64 / linux-x64 打包）：`squashfs-tools` + `zstd`（workflow 已 apt 安装）
- **macOS runner**（dmg 打包）：`zstd`（workflow 已 brew 安装），vpk 工具链随 `dotnet tool install -g vpk` 就绪

### 并行构建矩阵

| matrix.rid | os | vpk 指令 | 产物 |
|-----------|-----|---------|------|
| win-x64 | ubuntu-latest | `[win]` | Setup.exe + nupkg（跨平台打包） |
| linux-x64 | ubuntu-latest | `[linux]` | AppImage + nupkg |
| osx-x64 / osx-arm64 | macos-latest | `[osx]` | .dmg + nupkg（macOS 专用托盘，需 macOS 主机执行） |

矩阵 `fail-fast: false`：单个平台失败不阻塞其余平台，
但 `release` job 仍会整体失败（需全部成功后才发版）。

## 七、缓存与产物存储策略

**本仓库所有工作流均不使用 `actions/cache`**（2026-11 起）：依赖与打包历史都在每次运行时
重新获取，CI **不依赖缓存命中**，也不把任何运行状态外置到 Actions 缓存。

移除前存在的两类缓存都具有「条目只增不减」的结构性问题，且缓存内容是随版本累积的二进制产物：

| 已移除 | 体积量级 | 移除后替代 |
|--------|----------|------------|
| `release.yml` 的 `publish/history` 缓存 | 全部历史 delta + 最新 2 个 full 的 nupkg × 4 RID，估算 0.8–1.6 GB；key 含 `github.run_id` → 每次发版新建 4 个条目，旧条目滞留至 TTL | 每次由 `sync_velopack_history.py` 从 OSS 全量回填（OSS 是唯一真源，仅多一次下载） |
| `publish-web.yml` 的 `~/.nuget/packages` 缓存 | WASM 发布需 Avalonia 全 RID natives + wasm runtime pack，单条目数百 MB～1 GB 级 | 每次直接 restore；该 job 仅在正式版发布时运行，restore 开销可控 |

**约束**（新增缓存前必须核对）：

- 不缓存 `~/.nuget/packages` 与任何发布产物目录（`publish/history`、`publish/dist`、`web-out`、`web-pages`）。
- key **不得包含 `github.run_id` / `run_attempt`**——`actions/cache` 对已存在的 key 不覆盖，
  滚动 key 只会让条目净增而不被替换。
- 缓存必须只是加速：未命中时流水线仍能正确完成，且不会因为缓存缺失而改变行为。

历史目录本身只保留 nupkg 与 channel 文件；安装包、Portable.zip、`assets.*.json` 在暂存后即被清理
（`stage_velopack_artifacts.sh`），这部分与缓存无关。

### 构建产物（artifacts）

Actions storage 同时统计 artifacts 与 caches，而 artifacts 才是长期占用的大头：
`release.yml` 每次发布为 4 个 RID 各上传一份 `publish/dist/*`（自包含安装包 + nupkg，
单个 130–190MB），默认保留 **90 天**。这些产物唯一的用途是被 `publish.yml`
下载后生成 GitHub Release，发布完成后即为死数据（安装包已在 Release 与 OSS 上）。

因此 `upload-artifact` 显式设 `retention-days: 3`（构建 → 发版窗口只有分钟级，
3 天留作重试缓冲）。**新增 `upload-artifact` 必须显式设置 `retention-days`**，
不要让默认 90 天生效。历史堆积可通过 API 清理（按 id 逐个删，不支持前缀）：

```bash
REPO=<owner>/<repo>
gh api --paginate "repos/$REPO/actions/artifacts?per_page=100" \
  -q '.artifacts[] | select(.name | startswith("release-")) | .id' \
  | while read -r id; do gh api -X DELETE "repos/$REPO/actions/artifacts/$id"; done
```

> 注意：删除后若想用手动 `publish.yml` 重发旧版本，其 artifacts 已过期，需重跑构建。

### CodeQL（default setup → advanced setup）

2026-11 起改用仓库内的 `codeql.yml`（advanced setup），**必须在 Settings → Code security →
CodeQL analysis 关闭 default setup**，否则二者冲突、工作流不生效。

原因是 CodeQL 的 overlay 分析缓存（`codeql-overlay-base-database-*`）**不受仓库 YAML 控制**
（default setup 的工作流由 GitHub 动态生成），且 key 内含 commit sha + run_id，永不覆盖：

| 维度 | default setup（旧） | advanced setup（现） |
|---|---|---|
| 语言 | csharp + javascript + python | 仅 csharp |
| 构建模式 | autobuild | `manual`（`dotnet build` 桌面壳，避开 wasm-tools） |
| 触发 | 每次 push / PR 无条件 | 仅改动 `src/**` 等的 PR + 每周一 03:00 UTC + 手动 |
| 单次缓存增量 | ≈ 43.7MB（22.8 + 15.6 + 5.3） | **≈ 0**，见下 |
| 归零方式 | 只能手动删条目 | 结构性归零；改 `codeql.yml` 的 `on` 可再降频 |

**为什么 advanced setup 是零增量**（依据 `github/codeql-action@v4` 源码，非推测）：

- `src/config-utils.ts` 的 `validateOverlayDatabaseMode`：`buildMode !== BuildMode.None`
  且语言是 traced language（C# 是）时打印 "Falling back to creating a normal full database"
  并返回 `IncompatibleBuildMode` —— 不做 overlay 分析，自然没有 overlay base database。
- `src/overlay/caching.ts`：`cleanupAndUploadOverlayBaseDatabaseToCache` /
  `downloadOverlayBaseDatabaseFromCache` 在 `overlayDatabaseMode` 不匹配时直接 return。
- `src/config-utils.ts` 的 `isTrapCachingEnabled`：overlay 为 `None` 时在 hosted runner 上
  **默认开启** TRAP 缓存；`src/trap-caching.ts` 只在默认分支上传（≥10MB），
  而 weekly `schedule` 正在默认分支 —— 故 `codeql.yml` 显式传 `trap-caching: false`。

**显式取舍**：只扫 C# 且只构建桌面壳，所以 `src/SeatFlow.Browser` 的 C#、`wwwroot` 下的 JS、
`scripts/` 下的 Python 都不再被扫描；`manual` 模式每次全量分析，无增量加速。恢复全覆盖 =
重新引入随提交累积的缓存条目与更长的分析时间。若需恢复某语言，改 `languages` 前先评估这一代价。

## 八、脚本约定（scripts/ci/）

| 脚本 | 职责 |
|------|------|
| `upload_oss.py` | 上传产物至 OSS（凭据全部来自环境变量，无硬编码 URL/密钥） |
| `verify_pages_project.py` | Pages 发布前校验项目存在、为 Direct Upload、production branch `main`；成功时输出归一化 `api_base` 供 Wrangler 使用 |
| `stage_web_pages.py` | 暂存 Pages Direct Upload 产物：跳过 `.br`/`.gz`/`.map`，校验必需文件、Pages 限制与 `_framework` 指纹；`--clean` 仅清理本脚本写入同级归属标记的旧输出；校验/复制失败保留旧输出（非原子替换） |
| `resolve_pages_deployment.py` | 解析 Wrangler JSONL 中最后一条 `pages-deploy-detailed` 记录，校验 production / main / 项目 / commit 与 URL 形态后输出部署 URL |
| `verify_web_pages.py` | 对本次 Pages 部署 URL 做冒烟（入口、X-Frame-Options/nosniff、MIME、`.dat` 与 wasm 压缩、404、robots 与响应头；只读、无令牌）；`--wait-seconds` 内重试根路径 404/5xx/连接错误，403/429 仅在无既有失败时跳过 |
| `rotate_worker_secrets.py` | Cloudflare secrets-bulk 同步（多 Worker；CF API 基址可通过 `CF_API_BASE` 覆盖） |
| `fetch_previous.sh` | 封装 `vpk download http` 拉取上版本（仅预发布 delta 基础，容错） |
| `sync_velopack_history.py` | 以 OSS 为真源同步 Velopack 打包历史（全部 delta + 最新 2 full，双向对账，缺口报告） |
| `stage_velopack_artifacts.sh` | 暂存本次发布产物到 `publish/dist`；稳定版从历史目录清理安装包 |

> 旧在线版脚本 `upload_web_oss.py` 已随 Pages 迁移删除（上传/完整性校验/KV 切换/旧版本清理）；
> 在线版现由 `verify_pages_project.py`、`stage_web_pages.py`、`resolve_pages_deployment.py`、
> `verify_web_pages.py` 配合 `publish-web.yml` 完成。`scripts/ci/pages-deploy/` 的 `package.json` /
> `package-lock.json` 锁定 Wrangler 版本与完整性；`scripts/tests` 由
> `.github/workflows/scripts-tests.yml` 在 `scripts/**`、`wwwroot/**` 或自身工作流变更时运行。

除下列固定的发布契约常量外，所有 URL / 账号 / 渠道标识均通过 `vars` / `secrets` 注入，
脚本与工作流内无硬编码密钥。**例外**：`publish-web.yml` 固定 Pages 项目 `seatflow-online`、
生产分支 `main`、自定义域 `online.seatflow.work`、固定别名 `seatflow-online.pages.dev` 与
部署 URL 形态校验；`rotate_worker_secrets.py` 保留默认 Cloudflare API 基址与示例 Worker 名。
修改这些契约值时需同步代码、工作流与文档。
客户端应用内 `UpdateService.UpdateApiBase` 为运行时常量，如需统一参数化请另行处理。
