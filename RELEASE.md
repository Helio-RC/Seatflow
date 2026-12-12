# SeatFlow v2.5.0 发布说明

SeatFlow 2.5.0 是一次 Web 端能力升级 + 修复版：浏览器版正式成为**可安装的 PWA**——可以装进桌面或主屏幕以独立窗口运行，首次在线访问后**断网也能启动**；同时修掉 `.seatsets` 在 store 模式下导出的归档键重复类别前缀，导致换机/新装后导入「报成功但界面为空」的问题。桌面端交互与数据格式均未改动，已有会场、名单、快照与策略配置全部兼容，覆盖安装即可。

## 亮点

- **Web 版可安装为应用（PWA）**：Chrome / Edge 地址栏的「安装」、iOS 的「添加到主屏幕」都能用；装好后以独立窗口运行，有自己的图标、主题色与启动画面
- **断网也能启动**：首次在线访问时，页面会把本次真正加载过的资源回填进 Service Worker 缓存；之后断网（或直接离线打开已安装的应用）仍能进入工作台——数据本就存在浏览器 IndexedDB 里，排座、导入导出全部照常
- **静默更新**：新版本部署后由 Service Worker 在后台接管，用户下次打开即是新版本，不打断当前会话、不影响未保存的编辑
- **缓存不失控**：版本清单摘要发生变化时，在**下一次打开**清空上一代资源缓存，既避免新旧资源混用，也不会每发一版就多占约 18 MB
- **加载失败不再无声卡住**：15 秒内没有任何进度回调时，加载页会切到错误态并提示刷新，不再永远停在「正在加载」
- **`.seatsets` 导入修复**：store 模式导出的归档键被拼成 `Venues/Venues/xxx`、`Assignments/Assignments/xxx`，换电脑或新装导入时数据会落进嵌套子目录——界面显示为空，导入报告却仍是「成功 N 个文件」。导出端已修正；导入端同时兼容 2.0.0–2.4.1 的存量旧包（折叠一层重复前缀，并记一条 warning）
- **文档与文案精简**：README / CONTRIBUTING 去掉冗余条目与重复的 AI 指引；关于页中文描述去掉已移除的「插件扩展」提法（与英文描述对齐）；PWA 名称收紧为「SeatFlow 座流」，描述精简

## 依赖与工具链

本次无运行时依赖变更：Avalonia 12.2.1、Serilog 4.4.2 / Sinks.File 8.0.0、SkiaSharp 4.159.0、EPPlus 8.7.3、QuestPDF 2026.9.2、ReactiveUI.Avalonia 12.1.9、CommunityToolkit.Mvvm 8.4.2、Velopack 1.2.161 等维持 2.4.1 的版本。

开发流程侧：仓库移除了 PowerShell 版发布/清理脚本（只保留 `scripts/build/*.sh`）与 `dotnet r` 任务链（`run-script` 工具），统一使用 `dotnet build` / `dotnet test` / `dotnet publish` 与 `scripts/build/publish.sh`；仅影响本地开发，产物不变。

## 质量验证

- `dotnet build` 0 错误；单元测试 **812 项**通过、0 失败（Core / Application / Infrastructure / Presentation.Headless）
- Web 端 PWA 实测（Chrome）：`getInstallabilityErrors` 为空、manifest 解析无错误；单次在线访问后断网重载仍能进入主界面；模拟新版本发布后旧资源缓存被自动清理并重新回填
- `python3 scripts/version.py check`：全部版本号一致

## 升级说明

- 桌面：覆盖安装即可。文件格式未变（会场 1.1 / 名单 1.1 / 快照 1.0 / 设置 1.2），数据无需迁移
- 在线版：刷新页面即更新；**首次打开会重新下载约 18 MB 资源**，之后可以从浏览器「安装」并脱离网络使用
- 若此前用 store 模式导出过 `.seatsets`、且导入后数据落进了嵌套目录：用 2.5.0 重新导入同一文件即可（导入端会自动折叠重复前缀），原文件无需重新导出
- 已安装的 Web 应用无需卸载重装，下次启动会静默更新到本版

## 在线版

- [online.seatflow.work](https://online.seatflow.work) 随正式版自动切换（OSS 版本目录 + KV `current`），装为 PWA 后从图标启动即为独立窗口；不装也能在浏览器里正常使用

## 平台资产

- Windows x64：Setup 安装程序
- Linux x64：AppImage
- macOS：Intel 与 Apple Silicon 安装包
- 在线版（可安装为 PWA）：<https://online.seatflow.work>
