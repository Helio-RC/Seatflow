# Avalonia 12 拖放实现指南

> 本文档记录了 SeatFlow 座位安排页面（`SeatingArrangementView`）的拖放实现模式和踩坑记录。
> Avalonia 版本：12.0.4

## 核心 API

### 发起拖放

唯一正确方式：在 `PointerPressed` 处理器中调用 `DragDrop.DoDragDropAsync`。

```csharp
private async void OnPointerPressed(object? sender, PointerPressedEventArgs e)
{
    if (!ShouldDrag()) return;

    var data = new DataTransfer();
    var item = new DataTransferItem();
    item.Set(format, value);
    data.Add(item);

    var result = await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);

    // result != None → 拖放完成，不触发点击
    // result == None → 用户没有拖动，当作点击处理
    if (result != DragDropEffects.None) return;

    HandleClick();
}
```

**关键点：**
- `DoDragDropAsync` 是阻塞异步方法 — 用户松开鼠标或取消拖放后才返回
- 返回值区分拖放（`Move`/`Copy`）和点击（`None`），无需手动阈值检测
- **不要在 `PointerMoved` 中调用** — 事件已过按压阶段，内部手势检测无法工作

### 接收放置

目标元素**必须**设置 `DragDrop.AllowDrop="True"`，否则拖放事件（`DragOver`/`Drop`）根本不会传递到该元素。

```xml
<Border DragDrop.AllowDrop="True"
        DragDrop.DragOver="OnDragOver"
        DragDrop.Drop="OnDrop"
        DragDrop.DragLeave="OnDragLeave">
```

### 自定义数据格式

使用 `DataFormat.CreateInProcessFormat<T>` 创建进程内格式（同应用内拖放，不序列化出进程）：

```csharp
internal static class DragFormats
{
    public static readonly DataFormat<string> StudentDrag =
        DataFormat.CreateInProcessFormat<string>("SeatFlow_Student");
    public static readonly DataFormat<string> SeatDrag =
        DataFormat.CreateInProcessFormat<string>("SeatFlow_Seat");
}
```

| 方法 | 说明 |
|------|------|
| `CreateInProcessFormat<T>("name")` | 进程内格式，同应用内传输引用，性能最优 |
| `CreateStringApplicationFormat("app.name")` | 应用程序格式，可跨进程（但格式名需包含 `.`） |

## 数据读写

### 写入（发起方）

```csharp
var data = new DataTransfer();
var item = new DataTransferItem();
item.Set(DragFormats.StudentDrag, studentId);   // DataFormat<string>, string?
data.Add(item);
```

:::warning
`DataTransfer.Set()` 方法在 Avalonia 12.0.4 中**不存在**（文档中有但实际缺失）。必须用 `DataTransferItem`。
:::

### 读取（接收方）

```csharp
// 检查格式是否存在
private static bool DragHasFormat(IDataTransfer transfer, DataFormat format)
    => transfer.Items.Any(item => item.Formats.Contains(format));

// 读取字符串数据
private static string? DragGetString(IDataTransfer transfer, DataFormat<string> format)
{
    foreach (var item in transfer.Items)
    {
        if (item.Formats.Contains(format))
            return item.TryGetRaw(format) is string s ? s : null;
    }
    return null;
}
```

:::warning
`TryGetRaw(DataFormat)` 返回 `object?`，必须用 `is string s` 模式匹配解包。泛型重载 `TryGetRaw<T>(DataFormat<T>)` 不存在于 12.0.4。
:::

## 座位安排页面的交互模式

### 交互矩阵

| 操作 | 触发 | 数据 | 命令 |
|------|------|------|------|
| 点击已占座位 → 交换模式 | `PointerPressed` → click（`result == None`） | — | `ClickSeatCommand` |
| 拖动已占座位 → 空座位 | `PointerPressed` → drag | `StudentDrag` + `SeatDrag` | `SwapSeatCommand(dst=null)` |
| 拖动已占座位 → 已占座位 | `PointerPressed` → drag | `StudentDrag` + `SeatDrag` | `SwapSeatCommand` |
| 拖动列表学生 → 空座位 | `PointerPressed` → drag | `StudentDrag` | `AssignSeatCommand` |
| 拖动已占座位 → 垃圾桶 | `PointerPressed` → drag + `Trash_Drop` | `SeatDrag` | `RemoveStudentCommand` |
| 点击垃圾桶 | `Trash_PointerPressed` | — | `RemoveStudentCommand` |

### 座位 DragOver 验证逻辑

```csharp
private void Seat_DragOver(object? sender, DragEventArgs e)
{
    // 1. 先验证 sender 是座位 Border（不要在此之前设置 e.Handled）
    if (sender is not Border || DataContext is not SeatDisplayItem seat)
        return;  // 让事件继续冒泡

    // 2. 固定座位拒绝
    if (seat.IsFixed) { e.DragEffects = DragDropEffects.None; return; }

    // 3. 已占且不是从座位拖来的 → 拒绝（防止从未分配列表拖到已占位）
    if (seat.IsOccupied && !DragHasFormat(e.DataTransfer, DragFormats.SeatDrag))
    { e.DragEffects = DragDropEffects.None; return; }

    // 4. 不能拖到自己
    if (srcSeatId == seat.SeatId) { e.DragEffects = DragDropEffects.None; return; }

    // 5. 所有验证通过后设置"接受"状态
    seat.IsDragHover = true;
    e.DragEffects = DragDropEffects.Move;
    e.Handled = true;  // ← 最后才设置！
}
```

## 画布缩放/平移交互（M5 起内置到 SeatingCanvas）

> 历史说明：M0–M4 期间平移/缩放由 `Behaviors/CanvasZoomPan` + `Behaviors/ZoomOnScroll` 附加行为实现；
> M1 起 `SeatingCanvas` 内置矩阵变换（Ctrl+滚轮缩放、空白拖拽平移），M5 已删除这两个行为文件。
> 下方 NaN 哨兵方案是行为时代的实现记录，保留供理解「拖放与指针事件冲突」的解决思路。

拖放与画布缩放/平移共用指针事件。冲突解决：

### 座位 Border 上的按压

1. `SeatBorder_PointerPressed` → 调用 `DoDragDropAsync`
2. `DoDragDropAsync` 内部消费指针事件 → `PointerPressed` 不再冒泡到 `ScrollViewer`
3. `CanvasZoomPan.OnPointerPressed` 不会收到事件

**兜底保护**（空座位等不调用 `DoDragDropAsync` 的情况）：

```csharp
// CanvasZoomPan.OnPointerPressed
if (e.Source is StyledElement src && src.DataContext is SeatDisplayItem)
{
    sv.SetValue(PanOriginProperty, new Point(double.NaN, double.NaN));
    return;  // 跳过平移
}

// CanvasZoomPan.OnPointerMoved
if (double.IsNaN(origin.X)) return;  // 哨兵检查，防止默认 (0,0) 触发平移
```

## 触摸 / 手写笔的拖拽与双指缩放（2026-11）

触摸设备上系统 DnD 不可用，指针事件语义也与鼠标不同。现行实现分布在 `SeatingCanvas`（画布手势）与 `SeatingArrangementView.axaml.cs`（名单栏拖名字）。

### 触摸拖动未分配学生

- 触摸 / 手写笔**不要**在 `PointerPressed` 里 `await DragDrop.DoDragDropAsync`：触摸指针此时仍被列表捕获，`DragOver` / `Drop` 不会触发，`await` 永不返回，列表停在拖拽态、整页假死（鼠标路径不受影响，Avalonia 会释放鼠标捕获）
- 改为「选中 + 视图自己跟踪」：按下时选中该学生，在**两棵子树的共同祖先**（视图根，而非列表项 Border）上挂 `PointerMoved` / `PointerReleased` / `PointerCaptureLost`，再 `e.Pointer.Capture(this)`；只挂在列表项上时，指针移出列表区域后事件不会回来
- 移动超过 `TouchDragThreshold = 8px` 才进入拖拽（按下点与移动点都必须取**同一坐标系**，即 `e.GetPosition(this)`；用列表项 Border 坐标会把偏移量混进阈值），画布显示幽灵姓名胶囊（`SeatingCanvas.SetDragGhost`）并高亮可落座的目标
- 松手时统一走 `CanPlaceStudentOn`（`IsDisabled/IsFixed/IsOccupied` 全为 false）才落座；幽灵高亮、长按、松手三处共用这一判定，避免「高亮可放但落不下」或反过来的漂移
- `OnTouchDragPointerCaptureLost` 兜底清理：指针**仍按下**时丢捕获视为真打断，本次手势取消（不落座、不点击），下一次触摸照常可用
- 画布长按（`Gestures.Holding`，仅 `HoldingState.Started`）把当前选中的未分配学生放入命中的空座，作为触摸端更稳的替代手势；落座后调用 `SeatingCanvas.SuppressNextClick()` 抑制抬手产生的座位点击，避免立刻进入交换模式

### 画布单指手势

- 触摸 / 手写笔**没有左键**，`Properties.IsLeftButtonPressed` 恒为 `false`；放行条件是 `e.Pointer.Type is PointerType.Touch or PointerType.Pen`
- 单指状态机按指针身份（`_activePointer`）跟踪，第二根手指不污染当前手势；重写 `OnPointerCaptureLost` 并配合 `ResetPointerState()`，捕获丢失后不再停滞在拖拽/平移态
- 正常抬起的事件顺序是 `Released` 先于 `CaptureLost`（Headless 实测）：`CompleteGesture` 的 `finally` 已复位状态，随后到达的 `CaptureLost` 直接返回；`_isPointerPressed` 只用于判定「仍按下时丢捕获 = 真打断」

### 双指缩放

- 两根 `Touch` 指针**各记各的位置**（`_pinchFirstPosition` / `_pinchSecondPosition`）：共用一个字段时，任一手指移动都会覆盖另一根的位置，间距瞬间归零 → 缩放到头再弹回（抽搐的根因）
- 缩放用绝对值映射：`clamp(_pinchStartZoom * span / _pinchStartSpan, MinZoom, MaxZoom)`，不做逐帧增量累加（避免误差累积、比例对不上手指距离）
- 第二根手指按下时捏合优先接管单指拖拽；第三根手指既不重取基线也不参与计算，否则手势被「重启」、间距按错的两根手指算

### 平移边界

- `PanOffset` 统一经 `ClampPan`：每个方向至少保留 `min(板面尺寸, 75% 视口)` 可见（板面小于 75% 视口时整块可见），边界随缩放/窗口尺寸连续变化，不会把会场拖出视野；保留 25% 的余量是为了捏合缩放时锚点不被强行拉回中心
- `ResetView(zoom)` 同时重置缩放与平移（点击缩放百分比按钮走这里）

## 常见坑

| 问题 | 现象 | 原因 | 修复 |
|------|------|------|------|
| 拖不动 | 按下拖动无反应 | 使用 `PointerMoved` 启动拖放 | 改用 `PointerPressed` + `DoDragDropAsync` |
| 触摸拖名字整页假死 | 手指按住名字拖，页面失去响应 | 触摸路径也 `await DoDragDropAsync`，指针被捕获导致 `Drop` 不触发、`await` 永不返回 | 触摸/手写笔改走「选中 + 视图捕获指针自己跟踪」，鼠标仍走系统 DnD |
| 触摸拖拽阈值形同虚设 | 手指刚动 1px 就出现幽灵标签 | 按下点取 `e.GetPosition(border)`、移动点取 `e.GetPosition(this)`，差值恒含 Border 偏移 | 两处统一用 `e.GetPosition(this)`，阈值判定走 `PointerGesture.ExceedsThreshold` |
| 长按落座后立刻进入交换模式 | 长按放好学生，抬手后该座位被高亮为交换源 | 长按落座后抬手仍触发 `SeatClicked` | 落座后调用 `SuppressNextClick()`，只抑制一次点击 |
| 画布点按/拖动全失效 | 触屏上点座位、拖座位、平移都没反应 | `IsLeftButtonPressed` 在触摸/笔上恒为 `false` | 按 `PointerType.Touch or PointerType.Pen` 放行 |
| 双指缩放抽搐 | 一捏合缩放先掉到底再弹到顶 | 两根手指共用一个位置字段，间距被覆盖成 0 | 两指分别记位置，缩放按 `起点缩放 × 当前间距 / 起点间距` 计算 |
| 禁止光标 | 鼠标显示禁止符号 | 目标缺少 `AllowDrop="True"`，或 `e.Handled=true` 过早 + `DragEffects` 保持 `None` | 加 `AllowDrop`，`e.Handled` 移到验证后 |
| 拖不到垃圾桶 | 拖到垃圾桶上无反应 | 垃圾桶缺少 `AllowDrop="True"` | 加 `AllowDrop` |
| 拖动时画布乱移 | 座位拖动时画布同时平移 | 平移与座位拖放未隔离（行为时代 `CanvasZoomPan` 误触发） | M5 起由 `SeatingCanvas` 内部手势状态机隔离（历史方案：NaN 哨兵 + `OnPointerMoved` 检查） |
| `DataTransfer.Set()` 不存在 | CS1929 | 文档和实际 API 版本不一致 | 用 `DataTransferItem.Set()` + `DataTransfer.Add()` |
| `TryGetRaw` 返回 `object?` | 类型不匹配 | 泛型重载不存在 | 用 `is string s` 模式匹配 |
| `e.Handled` 导致子元素事件丢失 | 点击不触发点击命令 | `PointerPressed` 中设置 `e.Handled = true` 阻止事件冒泡 | 不设置 `e.Handled`，让系统处理 |
