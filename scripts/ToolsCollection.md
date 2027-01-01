# 工具集 (Tools Collection)

SeatFlow 项目的脚本工具集（Python / Node / C# 文件式脚本）。

## 前置条件

- Python 3.10+
- （可选）.NET 10 SDK — 用于 `dotnet build` 编译验证

---

# i18n — 本地化资源管理

管理三文件同步本地化资源：

- `src/SeatFlow.Presentation.Avalonia/Lang/Resources.resx` — zh-CN（中性语言）
- `src/SeatFlow.Presentation.Avalonia/Lang/Resources.en-US.resx` — English
- `src/SeatFlow.Presentation.Avalonia/Lang/Resources.Designer.cs` — 强类型访问器

## 快速开始

```bash
cd scripts

# 查看帮助
python3 i18n.py --help

# 查看所有子命令
python3 i18n.py list --help
```

## 子命令

### `list` — 列出资源 key

```bash
# 列出所有 key
python3 i18n.py list

# 按分类过滤
python3 i18n.py list --category Settings

# 显示可能未翻译的项（zh-CN == en-US）
python3 i18n.py list --missing-en

# 显示含格式占位符的 key
python3 i18n.py list --format-strings

# 正则搜索
python3 i18n.py list --pattern "Export"

# 导出为 JSON
python3 i18n.py list --output json

# 导出为 CSV
python3 i18n.py list --output csv > translations.csv
```

### `check` — 一致性校验

```bash
# 校验三文件一致性
python3 i18n.py check

# 自动修复排序问题
python3 i18n.py check --fix
```

校验项：
- 三文件 key 集合一致性
- key 命名规范（`Category_MeaningfulName` PascalCase）
- zh-CN 和 en-US 格式字符串参数数量匹配
- 空值检测
- XML 重复 key 检测

### `add` — 添加新 key

```bash
# 基本用法
python3 i18n.py add Settings_NewOption --zh "新选项" --en "New Option"

# 带注释
python3 i18n.py add Common_NewAction --zh "执行操作" --en "Execute" --comment "工具栏按钮"

# 预览变更
python3 i18n.py add Member_NewField --zh "新字段" --en "New Field" --dry-run

# 跳过确认
python3 i18n.py add Data_NewFormat --zh "新格式" --en "New Format" --force
```

### `modify` — 修改已有 key

```bash
# 仅修改中文
python3 i18n.py modify Settings_Title --zh "系统设置"

# 仅修改英文
python3 i18n.py modify Settings_Title --en "System Settings"

# 添加注释
python3 i18n.py modify Seating_Export --comment "导出按钮提示"

# 移除注释
python3 i18n.py modify Seating_Export --clear-comment

# 同时修改中英文和注释
python3 i18n.py modify Common_OK --zh "确定" --en "OK" --comment "确认按钮"
```

### `rename` — 重命名 key

```bash
python3 i18n.py rename Seating_Title Seating_WindowTitle
```

三文件同步重命名。

### `delete` — 删除 key

```bash
python3 i18n.py delete Old_ObsoleteKey
python3 i18n.py delete Temp_DebugKey --force   # 跳过确认
```

### `sync` — 重新生成 Designer.cs

```bash
# 预览
python3 i18n.py sync --dry-run

# 执行
python3 i18n.py sync
```

从 `Resources.resx` 的 key 列表重新生成 `Resources.Designer.cs` 中的所有属性。保留原有注释分隔符和代码结构。

### `export` — 导出为 CSV/JSON

```bash
# 导出为 CSV（供 Excel/Google Sheets 审核）
python3 i18n.py export -o translations.csv

# 导出为 JSON
python3 i18n.py export --format json -o translations.json
```

### `import` — 从 CSV/JSON 导入

```bash
# 从 CSV 导入（根据扩展名自动检测格式）
python3 i18n.py import translations.csv --dry-run
python3 i18n.py import translations.csv --force

# 从 JSON 导入
python3 i18n.py import translations.json --format json
```

导入时仅更新已存在的 key，不存在的 key 会警告并跳过。

CSV 格式要求：列名 `Key, zh-CN, en-US, Comment`。

JSON 格式要求：
```json
{
  "Common_OK": { "zh-CN": "确定", "en-US": "OK" },
  "Settings_Title": { "zh-CN": "设置", "en-US": "Settings", "comment": "页面标题" }
}
```

## 安全机制

### 自动备份

所有写入操作（`add`/`modify`/`rename`/`delete`/`sync`/`import`）在执行前自动备份三文件到 `Lang/.backup/` 目录，文件名格式为 `{原文件名}.{YYYYMMDD_HHMMSS}`。

备份目录已加入 `.gitignore`，不会被提交到版本控制。

### Dry-run 模式

所有写入命令支持 `--dry-run` 参数，展示变更摘要但不实际写入文件。

### 确认提示

写入操作默认要求用户输入 `y` 确认。使用 `--force` / `-f` 跳过确认。

### 原子性

先完成全部校验，再一次性写入所有文件。校验失败不会修改任何文件。

### XML 合法性

写入后立即重新解析验证 XML 格式正确。

## Key 命名规范

格式：`Category_MeaningfulName`（PascalCase，下划线分隔）

已知分类：

| 前缀 | 用途 |
|------|------|
| `About_` | 关于对话框 |
| `App_` | 应用级消息 |
| `Common_` | 共享 UI 标签 |
| `ConfigBlock_` | 配置块 UI |
| `Data_` | 数据加载/保存 |
| `Freeform_` | 自由布局管理 |
| `Gender_` | 性别标签 |
| `Oobe_` | 首次设置（OOBE） |
| `Home_` | 首页 |
| `Lang_` | 语言名称 |
| `Member_` | 成员管理 |
| `Nav_` | 导航栏 |
| `Seating_` | 座位安排 |
| `Settings_` | 设置页 |
| `Snapshot_` | 快照历史 |
| `Startup_` | 启动守卫 |
| `Strategy_` | 策略配置 |
| `Theme_` | 主题名称 |
| `Venue_` | 会场配置 |
| `Watchdog_` | 看门狗服务 |
| `Zoom_` | 缩放级别 |

格式字符串使用 `{0}`、`{1}` 占位符。建议以 `Fmt` 结尾命名。

## 常见工作流

### 添加新的 UI 文案

```bash
# 1. 添加 key，同步三文件
python3 i18n.py add Settings_AutoSave --zh "自动保存" --en "Auto Save"

# 2. 在 C# 代码中使用
# StatusMessage = Resources.Settings_AutoSave;

# 3. 或在 AXAML 中使用
# <TextBlock Text="{x:Static lang:Resources.Settings_AutoSave}" />

# 4. 验证
python3 i18n.py check
dotnet build
```

### 批量修改翻译

```bash
# 1. 导出为 CSV
python3 i18n.py export -o translations.csv

# 2. 在 Excel 中编辑 translations.csv

# 3. 预览导入
python3 i18n.py import translations.csv --dry-run

# 4. 执行导入
python3 i18n.py import translations.csv

# 5. 验证
python3 i18n.py check
dotnet build
```

### 重构清理

```bash
# 查找可能未翻译的项
python3 i18n.py list --missing-en

# 查找所有格式字符串（确认参数数量正确）
python3 i18n.py list --format-strings

# 全面检查
python3 i18n.py check
```

## 文件结构

```
scripts/
├── i18n.py          # 本地化资源管理
├── version.py       # 版本号管理
├── ToolsCollection.md  # 本文档
└── tests/
    ├── test_i18n.py     # i18n 单元测试
    └── test_version.py  # 版本管理单元测试

src/SeatFlow.Presentation.Avalonia/Lang/
├── Resources.resx          # zh-CN 资源文件
├── Resources.en-US.resx    # en-US 资源文件
├── Resources.Designer.cs   # 强类型访问器（由 sync 命令生成）
└── .backup/                # 自动备份目录（已 gitignore）
```

---

# version — 版本号统一管理

管理项目中的 3 类版本号：App 版本、文件格式版本、策略清单版本。

## 快速开始

```bash
cd scripts

# 查看版本概览
python3 version.py show

# 校验一致性
python3 version.py check

# 调整 App 版本
python3 version.py bump-app patch --dry-run
python3 version.py bump-app minor --force

# 调整文件格式版本（自动同步 Model 类）
python3 version.py bump-file roster --set 1.2 --dry-run
python3 version.py bump-file roster --set 1.2 --force

# 调整策略清单版本
python3 version.py bump-strategy FixedSeat --set 1.1.0 --force

# 同步 Model 类默认值
python3 version.py sync --dry-run
python3 version.py sync --force
```

## 子命令

| 命令 | 功能 |
|------|------|
| `show` | 显示全部版本号概览（App / 文件格式 / 策略） |
| `check` | 校验 15+ 处版本定义的一致性 |
| `bump-app [major\|minor\|patch\|--set X.Y.Z]` | 调整 App 版本 |
| `bump-file TYPE --set X.Y` | 调整文件格式版本（自动同步 Model 类 + JsonStudentWriter） |
| `bump-strategy ID --set X.Y.Z` | 调整策略清单版本（ID 或 ALL） |
| `sync` | 从 file_versions.json 同步所有 Model 类默认值 |

## 受管文件

| 体系 | 文件 |
|------|------|
| App 版本 | `src/SeatFlow.Presentation.Avalonia/Data/about.json` (zh-CN + en-US) |
| 文件格式版本 | `file_versions.json` + 7 个 Model C# 类 + `JsonStudentWriter.cs` |
| 策略清单版本 | 12 个 `Manifests/*.json` |

## 安全机制

与 i18n 脚本一致：自动备份到 `.version-backups/`、`--dry-run` 预览、`--force` 跳过确认。

---

# ui-inspect — UI 无头查看与采样

无头环境下对 Avalonia WASM 界面进行查看、交互与性能采样的工具链，
源自 UI 重构 M0–M6 的验证链路；完整命令与坐标标定见 `scripts/ui-inspect/README.md`，
性能口径、基线与复测结论见 `docs/UI_REFACTOR.md`。

| 脚本 | 用途 |
|------|------|
| `cdp.mjs` | CDP 可信输入（list/nav/click/key/eval/shot/size）——Avalonia WASM 渲染在单 canvas 上，MCP uid 点击不可用 |
| `capture-baseline.mjs` | 批量抓取 7 页截图（默认输出 `scripts/ui-inspect/baselines/`，已 gitignore） |
| `analyze-trace.mjs` | Chrome trace 分析（长任务 / INP / 场景聚合） |
| `png_analyze.py` | 纯标准库 PNG 像素分析，定位 canvas 内控件坐标 |
| `seq.mjs` | 交互序列回放（click/wait/key 脚本） |
| `seed-demo-data.cs` / `seed-demo-data.mjs` | 生成并注入演示数据（64 座会场 + 240 人名单 + Polar/Freeform/大教室） |

前置条件：WASM 站点在本机 8090 端口服务、内网 Chromium（chrome-devtools MCP，
`--browserUrl=http://localhost:3000`）、Node 24。

---

# ci — 发布流水线辅助脚本

CI / 发布流水线使用的脚本（凭据全部来自环境变量，无硬编码密钥）。

## sync_velopack_history.py — 同步 Velopack 打包历史

以 OSS `updates/` 为唯一真源，将历史 nupkg 同步到本地打包目录：

```bash
OSS_KEY_ID=... OSS_KEY_SECRET=... OSS_ENDPOINT=... OSS_BUCKET=... \
python3 scripts/ci/sync_velopack_history.py \
  --channel win-x64 --output-dir publish/history [--full-keep 2] [--dry-run]
```

- 保留集 = 全部 `-delta.nupkg` + 版本最高的 2 个 `-full.nupkg`
- 双向对账：下载缺失/大小不符（校验 size + MD5/ETag）；删除本地不在保留集的 `*.nupkg`
- 缺口报告：存在 full 但没有指向它的 delta 时列出（仅警告，不重建）
- 失败非零退出（发布硬失败）；`--dry-run` 只打印计划

## stage_velopack_artifacts.sh — 暂存发布产物

```bash
bash scripts/ci/stage_velopack_artifacts.sh <src-dir> <dist-dir> <version> <channel> <is-pre>
```

- 复制：安装包（`*.exe / *.AppImage / *.pkg / *.dmg`）、本次 full/delta nupkg、`releases.*.json`、`RELEASES-*`
- 排除：`assets.*.json`（vpk 内部文件）
- 稳定版（`is-pre != true`）：从 src 删除除 `*.nupkg` / `releases.*.json` / `RELEASES-*` 外的全部文件（安装包、Portable.zip、`assets.*.json`），保持历史目录精简（仅 nupkg + channel 文件，OSS 全量回填后目录不膨胀）

## fetch_previous.sh — 预发布 delta 基础

封装 `vpk download http` 拉取最新 full（仅预发布使用；稳定版由 sync 脚本接管）。

| 环境变量 | 说明 |
|---|---|
| `VPK_CHANNEL` | 渠道名（= matrix.rid） |
| `UPDATE_FEED_URL` | 更新源 base URL |
| `OUTPUT_DIR` | 输出目录（默认 `publish/out`） |

## stage_web_pages.py — 暂存 Pages Direct Upload 产物

供 `publish-web.yml` 把 WASM 构建产物整理成 Cloudflare Pages 上传目录（在线版发布流水线已迁移到
Pages，旧的 `upload_web_oss.py` 已删除）：

```bash
python3 scripts/ci/stage_web_pages.py --wwwroot web-out/wwwroot --out web-pages --clean
```

- 递归收集 `wwwroot` 下全部文件，跳过 `.br` / `.gz` / `.map`（大小写不敏感）；Pages 会自动压缩
  （含 `application/wasm`；`.dat` 由 `_headers` 声明为 `application/wasm` 以触发压缩），不上传预压缩副本
- 必需文件：`index.html`、`sw.js`、`manifest.webmanifest`、`404.html`、`robots.txt`、`_headers`、
  `_framework/dotnet.js`
- Pages 限制：最多 20,000 个文件、单文件 ≤ 25 MiB；`_framework/` 下的 `.wasm`/`.dat` 文件名必须带
  10 位小写字母数字内容指纹（immutable 缓存依赖文件名）
- 输出目录安全：非空默认拒绝，仅 `--clean` 允许清理；`--clean` 仅清理本脚本在同级写入
  `.<name>.seatflow-stage` 归属标记的旧输出（不会误删任意同名目录），并拒绝与 `wwwroot`
  相同/嵌套或包含 `wwwroot`、文件系统根、文件系统顶层目录、HOME、当前工作目录等危险路径
- 全部校验通过后才写入：先写同级临时目录，复制成功后再移除旧输出并改名（**非原子交换**）；
  校验或复制失败时保留旧输出、清理临时目录。成功时打印文件数、总字节、最大文件与跳过的
  `.br/.gz/.map` 数量；IO 异常（OSError）以统一 `✗ 暂存失败` 报告而非 traceback
- 升级前已存在的非空输出目录没有归属标记，首次需人工确认删除一次；之后 `--clean` 才会自动清理

## verify_web_pages.py — Pages 部署冒烟

对 `publish-web.yml` 本次 **production** 部署的随机 URL 做只读冒烟（无 Cloudflare 令牌，不跟重定向）：

```bash
python3 scripts/ci/verify_web_pages.py \
  --base-url "$DEPLOYMENT_URL" --build-dir web-pages [--wait-seconds 90]
```

- `--base-url` 必须是本次部署的 `*.pages.dev` 地址；拒绝固定别名 `seatflow-online.pages.dev` 与
  线上自定义域
- 检查 `/`（200、`text/html`、`X-Robots-Tag: noindex`、`X-Frame-Options: DENY`、
  `X-Content-Type-Options: nosniff`、`Cache-Control: no-cache`、响应含 `avalonia-splash`）、
  `/sw.js` 与 `/_framework/dotnet.js`（no-cache，后者不能是 HTML）、manifest
  （`application/manifest+json`）、带指纹 wasm 与 `.dat`（`application/wasm`、immutable +
  `max-age=31536000`、必须返回 br/gzip/zstd 压缩）、缺失路径与 `.br` 副本 404、`robots.txt`
- 403/429：仅当挑战发生前**尚无真实失败项**时，按 Cloudflare 对 runner 的挑战打印警告并以 0 退出；
  若挑战前已有失败项，仍按失败处理（非零退出）
- 根路径等待：`--wait-seconds`（默认 90s）内对 404、5xx 与连接错误重试；3xx/其它 4xx 立即交给
  断言判失败，超时也判失败
- 响应体读取异常按连接错误处理（根路径会重试）；HTTP 状态不符合预期时不再继续做头部断言，
  避免连带噪音

## verify_pages_project.py — Pages 项目预检

供 `publish-web.yml` 在构建前调用（避免项目/凭据问题浪费一次完整 WASM 构建）：

```bash
python3 scripts/ci/verify_pages_project.py --project seatflow-online
```

- 读取环境变量 `CF_ACCOUNT_ID`、`CF_PAGES_API_TOKEN`，可选 `CF_API_BASE`；
  缺任一必需 secret 直接失败
- 调用 Cloudflare API 校验项目存在、为 **Direct Upload**（`source` 为空）、
  production branch 为 `main`；错误响应（404/其他 HTTP/网络/JSON）统一为可读错误
- `CF_API_BASE` 兼容裸域名与带 `/client/v4` 的完整基址；成功时把归一化后的基址写入
  `GITHUB_OUTPUT` 的 `api_base`（供 Wrangler 的 `CLOUDFLARE_API_BASE_URL`）
- 不打印任何 secret 值；可单独手工运行（未设置 `GITHUB_OUTPUT` 时跳过输出写入）

## resolve_pages_deployment.py — 解析 Wrangler JSONL

`publish-web.yml` 在部署后、冒烟前调用：

```bash
python3 scripts/ci/resolve_pages_deployment.py \
  --jsonl "$WRANGLER_OUTPUT_FILE_PATH" --project seatflow-online --commit-sha "$COMMIT_SHA"
```

- 读取本次 Wrangler 输出 JSONL，取最后一条 `pages-deploy-detailed` 记录（忽略非法行与其它类型记录）
- 校验 `environment=production`、`production_branch=main`、`pages_project=seatflow-online`；
  带 `commit_hash` 时须与 `--commit-sha` 一致，缺失时告警继续
- `url` 必须是 `https://<id>.seatflow-online.pages.dev` 形态（拒绝固定别名、预览/自定义域、带路径或查询的 URL）
- 成功时把 `url` / `deployment_id` 写入 `GITHUB_OUTPUT`；未设置 `GITHUB_OUTPUT` 或读写失败均非零退出

## pages-deploy — Wrangler 依赖锁定

- `scripts/ci/pages-deploy/package.json` + `package-lock.json` 锁定 Wrangler **4.177.0** 与其传递依赖的
  tarball 完整性；`publish-web.yml` 用 `npm ci --prefix scripts/ci/pages-deploy --no-audit --no-fund`
  安装，不再用 `npx` 在部署时临时下载
- `package.json` 通过 `overrides.ws = 8.23.4` 覆盖 miniflare 固定的 `ws 8.23.1`（修复 4 个高危 DoS
  告警）；Wrangler 4.177.0 / miniflare 5.20261217.1 为当前最新，上游升级后复核并移除此覆盖
- 要求 Node ≥ 22.19（工作流使用 Node 24）；`node_modules/` 已被 `.gitignore` 排除

## scripts/tests 与 CI

- 本地运行：`cd scripts && python3 -m pytest tests/ -v`
- `sw.js` 导航缓存测试：`node --test scripts/tests/test_sw_navigation_cache.mjs`（Node 内置 test runner，
  用 vm 加载真实 `sw.js` 验证根路径 / 重定向 / 非根路径的缓存写入行为）
- `.github/workflows/scripts-tests.yml` 在 `scripts/**`、`wwwroot/**` 或自身工作流文件变更时运行上述测试；
  覆盖 `stage_web_pages.py`、`verify_web_pages.py`、`verify_pages_project.py`、
  `resolve_pages_deployment.py`（以及既有脚本）的离线单元测试，另外覆盖 `_headers`/404 静态约束与
  SW 导航缓存；不访问真实 Cloudflare
