# 文档索引

> 本文档是项目所有文档的导航地图。AI 辅助开发时应先阅读本索引，了解改什么代码需要联动更新哪些文档。

## 文档地图

```
README.md                     ← 项目入口，功能概览 + 开发状态
├── CHANGELOG.md               ← 版本变更记录
├── CONTRIBUTING.md            ← 开发环境、编码约定、添加功能流程
├── AGENTS.md                  ← AI 编码代理指南（唯一来源；含文件版本/迁移/JSON 约定）
├── .github/docs/RELEASE_FLOW.md ← CI/发布流水线说明（release/publish/publish-web（Pages）/scripts-tests、delta 链、缓存、Secrets）
├── scripts/
│   ├── i18n.py                ← i18n 资源管理脚本
│   ├── ToolsCollection.md                ← 脚本完整文档（i18n / version / ui-inspect / ci）
│   ├── ui-inspect/             ← UI 无头查看/交互/性能采样工具链（WASM + CDP trace）
│   ├── clean.sh               ← 清理 bin/obj
│   └── publish.sh             ← 多平台发布
├── ARCHITECTURE.md            ← 架构设计、分层、数据流、安全策略
├── docs/
│   ├── INDEX.md               ← 本文件
│   ├── LOGGING.md              ← 日志系统设计文档（等级规范、分模块覆盖、输出格式、最佳实践）
│   ├── Phases.md              ← 实现阶段、任务分解、工时估算
│   ├── ONBOARDING_GUIDE.md    ← OOBE 首次设置设计文档（覆盖层、真实数据、交接卡）
│   ├── UI_REFACTOR.md         ← UI 重构记录（M0–M6：诊断基线、IA/技术决策、性能复测、遗留）
│   ├── SEATSETS_FORMAT.md     ← .seatsets 数据包格式规范（导出/导入/校验）
│   ├── StrategyDataResilience.md ← 策略数据持久化与容错分析
│   ├── WebDeployment.md       ← Web/WASM 部署指南（Pages 在线版发布、切换/冷备、PWA、平台差异、JS 桥、已知限制）
│   └── adr/
│       ├── ADR-001-avalonia-ui-framework.md        ← 选择 Avalonia UI 的决策
│       ├── ADR-002-mvvm-framework.md               ← 选择 CommunityToolkit.Mvvm 的决策
│       ├── ADR-003-layered-architecture.md ← 分层架构决策
│       ├── ADR-004-strategy-pattern-for-seating.md ← 策略模式座位安排决策
│       ├── ADR-005-command-pattern-for-undo-redo.md ← 命令模式撤销/重做决策
│       ├── ADR-006-strategy-pipeline-fill-in-order.md ← 策略管道 Fill-in-Order + 依赖策略三态
│       ├── ADR-008-onboarding-demo-data-injection.md ← 引导系统纯内存示例数据注入（被 ADR-016 取代）
│       ├── ADR-009-arrangement-counter.md ← 排座次数计数器客户端实现
│       ├── ADR-010-velopack-oss-distribution.md ← Velopack 自动更新与 OSS 分发架构
│       ├── ADR-011-keyboard-shortcuts.md ← 全局键盘快捷键系统（Behavior + Tunnel + 设置开关）
│       ├── ADR-013-remove-plugin-system.md ← 移除插件系统（2026-09）
│       ├── ADR-014-reactiveui-and-canvas-architecture.md ← UI 技术架构（ReactiveUI 共存 + 自绘 SeatingCanvas，部分取代 ADR-002）
│       ├── ADR-015-responsive-layout-tiers.md ← 响应式三档布局与手机档导航（扩展 ADR-014 断点设计）
│       ├── ADR-016-oobe-replaces-codewf-guide.md ← OOBE 覆盖层取代 CodeWF Guide（取代 ADR-008）
│       └── ADR-017-row-shift-and-strategy-exclusivity.md ← 整排移动的基准快照/位移规则与通用策略互斥声明
└── docs/presentation/
    ├── Design_Spec.md        ← UI 设计规范（色板、字体、间距）
    ├── DragDrop.md           ← Avalonia 12 拖放实现模式与踩坑记录
    └── Fluent_Icons.md       ← 已使用的 FluentUI 图标清单
└── docs/superpowers/
    ├── specs/                ← 设计文档（YYYY-MM-DD-<topic>-design.md，头脑风暴产出，先于实现）
    │   ├── 2026-09-05-avalonia-wasm-web-design.md
    │   ├── 2026-10-03-velopack-delta-chain-cache-design.md
    │   ├── 2026-11-08-api-base-migration-design.md
    │   ├── 2026-11-28-xlsx-workspace-recovery-design.md ← 从导出的 xlsx 恢复工作区（载荷/三步导入/落盘规则）
    │   └── 2026-12-09-web-pwa-design.md ← Web 端 PWA（manifest/图标/SW 缓存策略/版本清理/Avalonia SW 取舍）
    └── plans/                ← 实施计划（YYYY-MM-DD-<topic>.md，spec 之后、编码之前）
        ├── 2026-10-03-velopack-delta-chain-cache.md
        ├── 2026-11-08-api-base-migration.md
        ├── 2026-11-28-xlsx-workspace-recovery.md
        ├── 2026-12-09-web-pwa.md
        ├── 2026-12-26-venue-door-pick-and-adaptive-preview.md ← 会场页门点击放置与自适应预览
        └── 2027-01-01-row-shift-and-strategy-exclusivity.md ← 整排移动与策略互斥实施计划
```

## 文档职责与联动规则

### README.md
- **覆盖**: 项目简介、核心功能列表、开发阶段状态表、文档导航
- **何时更新**: 新增功能、阶段推进、文档增删
- **关联文档**: 几乎所有文档（作为入口）

### AGENTS.md
- **覆盖**: AI 编码代理主指南：构建/测试命令、架构摘要、策略管道、代码模式、文件版本与迁移、JSON 约定、脚本工具链
- **何时更新**:
  - 新增/修改构建命令
  - 架构变更（分层、导航、启动流程）
  - 新增代码模式或约定
  - **新增文件类型版本迁移**（更新版本表、迁移步骤）
  - JSON 序列化约定变更
- **关联文档**: docs/INDEX.md、ARCHITECTURE.md、Phases.md、CONTRIBUTING.md

### ARCHITECTURE.md
- **覆盖**: 项目目标、分层架构、领域模型、策略引擎、数据存储、安全设计、跨平台设计
- **何时更新**:
  - 分层职责变更
  - 新增策略或修改策略管道
  - 数据模型结构变更
  - 存储/快照/加密方案变更
  - **文件版本管理机制变更**（更新 5.3 节）
- **关联文档**: Phases.md、docs/adr/

### docs/Phases.md
- **覆盖**: 实现阶段规划、具体任务清单、技术栈版本、风险分析
- **何时更新**:
  - 阶段任务完成或新增
  - 技术栈升级
  - **项目结构变化**（更新目录树）
- **关联文档**: ARCHITECTURE.md

### CONTRIBUTING.md
- **覆盖**: 环境搭建、项目结构、编码约定、提交约定、**文件版本管理开发流程**
- **何时更新**:
  - 开发流程变更
  - 编码约定变更
  - **添加新文件类型或迁移步骤的示例代码**
- **关联文档**: AGENTS.md、ARCHITECTURE.md

### docs/adr/ADR-*.md
- **覆盖**: 特定技术决策的上下文、方案对比、最终选择
- **何时更新**: 推翻或重大修改既有决策时
- **关联文档**: ARCHITECTURE.md（引用 ADR）

### .github/docs/RELEASE_FLOW.md
- **覆盖**: GitHub Actions 发布流水线（release / publish / publish-web（Cloudflare Pages Direct Upload）/ scripts-tests / worker-secret-sync）、Pages 预检/部署/冒烟、在线版切换与冷备、delta 链与缓存策略、所需 Secrets/Vars、scripts/ci 脚本
- **何时更新**: 工作流结构、触发条件、发布步骤、delta/缓存策略、secrets/vars 变更
- **关联文档**: AGENTS.md（脚本工具）、scripts/ToolsCollection.md、docs/adr/ADR-010

### scripts/ToolsCollection.md
- **覆盖**: 项目脚本完整参考（i18n / version / ui-inspect 等），包括子命令、安全机制、命名规范、常见工作流
- **何时更新**: 脚本新增子命令、修改校验规则、修改工作流
- **关联文档**: AGENTS.md（i18n 节、Scripts 节）

### docs/presentation/Design_Spec.md
- **覆盖**: 色板、排版层级、间距系统、圆角、布局模式
- **何时更新**: 视觉规范变更、新增 Token
- **关联文档**: Fluent_Icons.md

### docs/presentation/Fluent_Icons.md
- **覆盖**: 项目中已使用的所有 FluentUI 图标名称
- **何时更新**: 新增或替换图标时
- **关联文档**: Design_Spec.md

### docs/presentation/DragDrop.md
- **覆盖**: Avalonia 12 拖放 API 正确用法、`PointerPressed` + `DoDragDropAsync` 模式、数据格式创建/读写、画布平移/缩放与拖放冲突处理（SeatingCanvas 内置，CanvasZoomPan 已退役）、常见坑及修复
- **何时更新**: 新增拖放交互、Avalonia 版本升级后 API 变更、发现新的拖放坑
- **关联文档**: AGENTS.md（Behaviors 节）、SeatingArrangementView.axaml.cs

### docs/WebDeployment.md
- **覆盖**: Web/WASM 浏览器版构建与部署、在线版 Pages 发布、切换与冷备（含 PWA 人工验收与冷备期紧急切回）、响应头/404/重定向、PWA 与离线缓存、平台差异、JS 互操作桥、已知限制与排障
- **何时更新**: 双壳结构、存储抽象、浏览器平台实现、在线版发布流程或部署要求变更
- **关联文档**: ARCHITECTURE.md（6.4 双壳架构）、AGENTS.md（Web/WASM 双壳）

### docs/UI_REFACTOR.md
- **覆盖**: UI 重构（M0–M7）的完整记录：背景与 D1–D12 决策、诊断基线与根因 RC-1–RC-5、新 IA 与方向 B 视觉、技术架构决策（链 ADR-014）、里程碑交付、性能验收与复测结果、已知遗留与工具链
- **何时更新**: 修改页面生命周期/横切服务/外壳 IA/响应式布局时；性能指标复测后追加；遗留项收敛后更新
- **关联文档**: ADR-014、ADR-015、ADR-002（部分取代）、Design_Spec.md、AGENTS.md（UI 模式节）、DragDrop.md、WebDeployment.md

### scripts/ui-inspect/
- **覆盖**: 无头环境下 Avalonia WASM 界面的查看/交互/性能采样工具链（CDP 可信输入、批量截图、trace 分析、像素定位、演示数据注入）
- **何时更新**: 工具新增/修改、标定坐标变化、WASM 发布链路变化
- **关联文档**: docs/UI_REFACTOR.md（性能口径）、scripts/ToolsCollection.md、AGENTS.md（Test stack 节）

## 常见变更场景的文档联动清单

| 变更场景 | 需更新的文档 |
|---|---|
| 新增/修改/删除 .resx 资源 key | scripts/ToolsCollection.md（如新增工作流）、AGENTS.md（i18n 节工具链） |
| 新增文件类型版本迁移 | AGENTS.md、ARCHITECTURE.md（5.3 节）、CONTRIBUTING.md（示例代码）、Phases.md（Phase 7 状态） |
| 新增策略实现 | ARCHITECTURE.md（4.4/4.5 节）、Phases.md、AGENTS.md（架构摘要） |
| 新增/修改策略配置 | 更新 manifest JSON（`Manifests/{Id}.json`）中的 `parameters`/`codeBlocks`；CONTRIBUTING.md（声明式配置） |
| 修改策略配置 UI | 更新 manifest JSON，不修改 C#（声明式驱动） |
| 新增页面 | AGENTS.md（导航枚举值 + Patterns）、Design_Spec.md（如有新图标） |
| 修改数据模型 | ARCHITECTURE.md（3.x 节）、Phases.md |
| 修改 JSON 序列化格式 | AGENTS.md（JSON 约定）、CONTRIBUTING.md（字段约定） |
| 修改后端 API 地址/端点 | AGENTS.md（关键模式与约定「后端地址」）、docs/adr/ADR-009（计数器 BaseAddress）、docs/WebDeployment.md（在线版启动计数）、CHANGELOG.md |
| 修改快照/完整性检测逻辑 | AGENTS.md（快照完整性检测/轮转/嵌入）、ARCHITECTURE.md（5.3 节） |
| 修改构建/测试流程 | AGENTS.md、CONTRIBUTING.md、README.md |
| 修改 Web/WASM 双壳、存储抽象或浏览器平台实现 | docs/WebDeployment.md、ARCHITECTURE.md（6.4 节）、AGENTS.md（Web/WASM 双壳）、README.md |
| 修改 Web 端 PWA（manifest / sw.js / 图标 / 离线缓存） | docs/WebDeployment.md（「PWA 与离线缓存」）、AGENTS.md（双壳段 PWA 摘要）、CHANGELOG.md |
| 修改在线版发布/托管（Pages 部署、响应头、自定义域、切换/冷备、PWA 人工验收） | docs/WebDeployment.md、.github/docs/RELEASE_FLOW.md、AGENTS.md（PWA 摘要）、CHANGELOG.md |
| 修改页面生命周期/横切服务/外壳 IA（M0–M6 重构） | docs/UI_REFACTOR.md、ADR-014、AGENTS.md、Design_Spec.md |
| 修改响应式断点/手机档布局/外壳导航（M7） | ADR-015、docs/UI_REFACTOR.md、docs/presentation/Design_Spec.md、AGENTS.md、docs/WebDeployment.md（Web 行为） |
| 推进开发阶段 | README.md（状态表）、Phases.md |
| 修改 CI/发布流水线（workflows / scripts/ci） | .github/docs/RELEASE_FLOW.md、scripts/ToolsCollection.md、AGENTS.md（脚本工具）、CHANGELOG.md |
