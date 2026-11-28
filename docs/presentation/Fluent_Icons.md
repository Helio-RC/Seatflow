# Fluent UI Icons Reference

This file records all Fluent UI System Icons used in SeatFlow, sourced from the `FluentIcons.Avalonia` NuGet package.

NuGet: `FluentIcons.Avalonia` v2.1.325  
XAML namespace: `xmlns:fic="using:FluentIcons.Avalonia"`  
Enum namespace: `xmlns:ficEnum="clr-namespace:FluentIcons.Common;assembly=FluentIcons.Common"`  

Usage: `<fic:FluentIcon Icon="{x:Static ficEnum:Icon.{Name}}" FontSize="18"/>`

---

## Navigation Icons (Sidebar)

| Icon Name | Fluent UI Name | Usage |
|-----------|---------------|-------|
| `DataUsage` | 📊 Data Usage | 人员管理 / Data Management |
| `Building` | 🏗️ Building | 会场配置 / Venue Configuration |
| `Options` | ⚙️ Options | 策略配置 / Strategy Configuration |
| `Grid` | 📐 Grid | 座位安排 / Seating Arrangement |
| `History` | 🕐 History | 历史快照 / Snapshot History |
| `Settings` | ⚙️ Settings | 设置 / Settings |
| `Info` | ℹ️ Info | 关于 / About |

## Action Icons (Sidebar Toggle)

| Icon Name | Fluent UI Name | Usage |
|-----------|---------------|-------|
| `PanelLeftContract` | ◀ Panel Left Contract | 折叠侧边栏 / Collapse sidebar |
| `PanelLeftExpand` | ▶ Panel Left Expand | 展开侧边栏 / Expand sidebar |

## Action Icons (General Operations)

| Icon Name | Fluent UI Name | Usage |
|-----------|---------------|-------|
| `ArrowDownload` | ⬇ Arrow Download | 导入 / Import |
| `ArrowUpload` | ⬆ Arrow Upload | 导出 / Export |
| `Save` | 💾 Save | 保存 / Save |
| `ArrowUndo` | ↩ Arrow Undo | 撤销 / Undo |
| `ArrowRedo` | ↪ Arrow Redo | 重做 / Redo |
| `Add` | ➕ Add | 添加 / Add |
| `Delete` | 🗑 Delete | 删除 / Delete |
| `ArrowSync` | 🔄 Arrow Sync | 刷新 / Refresh |

## Workbench Empty-State Tips (data-driven)

与上面写死在 XAML 的图标不同，工作台空态提示的图标来自 `Data/tips.json` 的 `icon` 字段（枚举名字符串），
运行时由 `Helpers/TipCatalog` 经 `Enum.TryParse<Icon>` 解析；名字写错时只丢图标并记 warning，不丢整条提示。

| Icon Name | Fluent UI Name | 用途 / Usage |
|-----------|---------------|-------|
| `ArrowSync` | 🔄 Arrow Sync | 长按连续生成 / Hold to keep generating |
| `ArrowSwap` | ⇄ Arrow Swap | 拖动交换座位 / Drag to swap seats |
| `Delete` | 🗑 Delete | 拖入垃圾桶移除 / Drop onto trash to remove |
| `ZoomIn` | 🔍 Zoom In | Ctrl+滚轮缩放画布 / Ctrl+scroll to zoom |
| `Save` | 💾 Save | Ctrl+S 保存 / Ctrl+S saves |
| `Clock` | 🕐 Clock | 版本与当前时间 / Version and current time |

---

## How to Find Icons

All available icon names can be listed via:

```csharp
using System.Reflection;
var asm = Assembly.LoadFrom("FluentIcons.Common.dll");
var t = asm.GetType("FluentIcons.Common.Icon");
foreach (var n in Enum.GetNames(t)) Console.WriteLine(n);
```

Search the official Fluent UI System Icons catalog at:  
https://aka.ms/fluentui-system-icons
