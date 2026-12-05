# SeatFlow v2.4.1 发布说明

SeatFlow 2.4.1 是一次触摸交互修复 + 依赖升级版：在 2.4.0 的「导入结果」与画布手势基础上，修复了触屏 / 手写笔拖动学生的启动阈值、长按落座后误入交换模式、落座目标高亮与实际规则不一致等问题，统一了触摸落座的异步与异常处理，并把全部可升级依赖刷到当前最新稳定版。触摸修复内容与预发布 `2.4.1-beta.1` 相同，正式版另含依赖升级；已有会场、名单、快照与策略配置全部兼容，覆盖安装即可。

## 亮点

- **触摸拖动 8px 阈值修复**：此前按下点取列表项坐标、移动点取视图坐标，偏移量恒被计入阈值，手指轻微抖动就会进入拖拽；现在两处统一坐标系，4px 级微动保持点选、超过 8px 才出现幽灵标签
- **长按落座后不再进入交换模式**：长按把选中学生放入空座后，抬手不再补发一次座位点击，避免刚放好的座位被立刻当作交换源
- **落座目标判定统一**：已占 / 固定 / 禁用座位不再显示为可落座，幽灵标签与实际落座规则一致；触摸、长按、鼠标路径共用同一判定
- **异常不再静默**：触摸 / 长按落座统一走 `SafeExecuteAsync` 记录并提示；系统拖放被外部打断时写入日志，不再静默吞掉
- **手势代码与文档整理**：画布指针状态机与双指缩放拆到独立文件（行为不变），阈值判定收敛到 `PointerGesture`；平移边界按实际规则描述（至少保留 `min(板面, 75% 视口)` 可见）
- **Avalonia 12.2.1**：上游连修三处触屏问题——触摸 / 手写笔下 `Tapped` 不再在 `DoubleTapped` 之后重复触发（避免双击被当成第二次单击）、Windows 触摸 / 手写笔拖放恢复、Wayland 触摸事件不再带尾帧
- **依赖全部刷新**：Serilog 4.4.2 / Serilog.Sinks.File 8.0.0（`Fatal` 立即刷盘、周期刷盘与释放并发不再抛 `ObjectDisposedException`）、SkiaSharp 4.159.0（托管与 Linux 本地资产同步）、xunit.v3 4.0.4 / runner 4.0.2

## 依赖与工具链

| 组件 | 2.4.0 | 2.4.1 |
|---|---|---|
| Avalonia（Desktop / Browser / Fluent / Inter / Headless / Skia） | 12.2.0 | 12.2.1 |
| Serilog | 4.4.1 | 4.4.2 |
| Serilog.Extensions.Logging | 11.0.0 | 11.0.1 |
| Serilog.Sinks.File | 7.0.0 | 8.0.0 |
| SkiaSharp / SkiaSharp.NativeAssets.Linux | 4.158.0 | 4.159.0 |
| xunit.v3（3 个测试项目） | 4.0.3 | 4.0.4 |
| xunit.runner.visualstudio | 4.0.1 | 4.0.2 |

`SeatFlow.Presentation.Tests` 继续锁定 xunit.v3 3.2.2（Avalonia.Headless.XUnit 12.2.1 仍按 `xunit.v3.extensibility.core` 3.2.2 编译，4.0.x 会 `MissingMethodException`）。ReactiveUI.Avalonia 12.1.9、CommunityToolkit.Mvvm 8.4.2、EPPlus 8.7.3、QuestPDF 2026.9.2、CsvHelper 34.1.0、Markdig 1.6.0、OpenTelemetry 1.21.0、Microsoft.Extensions 11.0.0、Velopack 1.2.161 等已是当前最新稳定版，本次未改动（Velopack 1.3.x 仍为预发布）。

## 质量验证

- `dotnet build`（Debug / Release）均 0 错误
- 全部单元测试 808 项通过、0 失败（Core / Application / Infrastructure / Presentation.Headless 四层）

## 升级说明

- 覆盖安装即可（Windows Setup / Linux AppImage / macOS 安装包）
- 所有已有数据（会场、名单、快照、策略配置）自动兼容，无需手动迁移
- 从 `2.4.0` 或 `2.4.1-beta.1` 升级：覆盖安装即可，数据与设置不变
- 鼠标 / 键盘操作路径未改动；本次修复集中在触屏 / 手写笔的拖动、长按与双指缩放
- 使用在线版时刷新页面即可获得新版本

## 在线版

- [online.seatflow.work](https://online.seatflow.work) 随正式版自动更新，本次的触摸修复与 Avalonia 12.2.1 的触屏改进在浏览器版同样生效（数据仍保存在浏览器本地）

## 平台资产

- Windows x64：Setup 安装程序
- Linux x64：AppImage
- macOS：Intel 与 Apple Silicon 安装包
- 在线版：<https://online.seatflow.work>
