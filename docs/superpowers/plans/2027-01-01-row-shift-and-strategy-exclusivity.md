# 整排移动与策略互斥实施计划

日期：2027-01-01

## 范围

- 新增独立策略「整排移动」（`RowShift`），与随机填充并列，不是它的依赖策略。
- 本轮只做整排移动与通用互斥声明；「打乱大组」不实现、不出现在策略列表。
- 只支持 Grid 会场；Polar/Freeform 启用时阻止生成。
- 方向、移动排数、斜移列数为全局策略参数。

## 已确认规则

### 基准与首次初始化

- 基准 = 同 `LayoutId` + 同 `DatasetId` 的最近已保存快照；
  最新匹配快照必须有嵌入会场布局，否则视为无可用基准（不回溯旧快照）。
- 无可用基准：纯随机初始化（固定座位之外），不运行依赖策略；
  UI 仅对这一次自动保存初始快照，后续移动需手动保存。
- 上一轮整排移动结果未保存时，再次生成会提示并阻止；该模式下禁用连续生成。
- 学生按 ID 匹配：新增学生不参与、删除学生忽略并告警。
- 当前和基准中都存在且当前未固定的座位进入循环；新增座位不进入循环、保持为空；
  基准中已存在的空座位也进入循环。
- 固定座位不进入循环、学生不移动；基准中已固定到别处的学生从移动源剔除。

### 移动

- 方向：向前、向后、斜前左、斜前右、斜后左、斜后右。
- 向前 = 行号减小，向左 = 列号减小；排数/列数都是一次移动的总位移。
- 当前 Grid 行列范围内按位移向量取模建立轨道，缺座/禁用座位自动跳过，
  剩余座位首尾相接形成闭合循环；空位随循环移动。
- 与随机会话相同，固定座位策略继续运行；与 `RandomFill`、`FrontRowRotation`、
  `HeightPriority`、`SnakeOrder`、`Defrag` 互斥。

### 互斥交互

- manifest 增加 `exclusiveWith`（对称）。
- 策略页启用一项时自动关闭当前已启用的互斥项并提示。
- 载入或导入配置发现互斥冲突时，保留原有策略、关闭整排移动并提示。
- Application 生成前做同一归一化，避免非法组合静默执行。

## 实现拆分

1. Core：`RowShiftStrategy`、`RowShift.json`、`StrategyConflictRules`、
   `StrategyManifest.ExclusiveWith` / `StrategyDisplayInfo.ExclusiveWith`。
2. Application：`RowShiftHistoryLoader`、Facade 生成流程接线、冲突归一化、
   参数映射、DI 注册。
3. Presentation：策略页自动禁用/载入归一化；工作台生成前校验、
   首次自动保存、未保存阻止、连续生成禁用；新增 i18n。
4. 测试：Core 位移/边界/固定座位/名单变化，Application 基准加载与生成集成，
   Presentation 互斥交互与工作台拦截。
5. 文档：AGENTS、ARCHITECTURE、Phases、README、CONTRIBUTING、
   StrategyDataResilience、ADR-017 与本计划。

## 验证

- Core/Application 定向测试：`--filter "FullyQualifiedName~RowShift"`
- Presentation 定向测试：`--filter-class "*RowShiftUiTests*"`
- 全量 `dotnet build` 与 `dotnet test`

## 评审后补充（实现加固）

- 固定座位由管线保证恒先执行；整排移动因原座位不可用未能安排学生时保留未分配并显式告警；
  位移步长等于行列数倍数时使用独立“未产生位移”提示。
- 基准快照排除 `snapshotKind=rollbackBackup` 的回滚前自动备份；回滚完成额外保存带 `snapshotKind=rollbackResult` 的恢复态普通快照。
  临时修改态跳过首次自动保存并提示手动保存。
- 互斥解析规则统一到 Core；Application 生成前归一化与 `GetEffectiveStrategySelectionAsync`
  （含依赖策略，且在请求策略过滤前完成）共用规则，工作台使用该查询，策略页本地冲突图/载入归一化也复用 Core 规则；
  策略执行状态改用工作区结构化事实，不再以消息键作为状态。
- 策略页“保存当前”同步保存被自动关闭的互斥项；冲突提示走对话框门并捕获异常。
- 数字参数兼容内存浮点与持久化 JSON 小数；补齐前排轮换 `HistoryWindowSize` 参数的应用与提取。
- 生成失败恢复 facade 的当前工作区/会场/名单指针；工作台策略查询失败时 fail-closed。
