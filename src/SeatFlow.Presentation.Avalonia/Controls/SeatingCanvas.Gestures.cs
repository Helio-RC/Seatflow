using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;

namespace SeatFlow.Presentation.Avalonia.Controls;

/// <summary>
/// 座位画布的指针手势：单指拖拽/平移、双指捏合缩放、捕获丢失与手势结束兜底。
/// 与绘制 / 几何命中 / 布局分离，便于单独维护手势状态机（行为与拆分前一致）。
/// </summary>
public sealed partial class SeatingCanvas
{
    // ─────────────── 指针交互 ───────────────

    private string? _dragSeatId;
    private string? _dragTargetId;
    private bool _isDragging;
    private bool _isPanning;
    private Point _pointerPosition;
    private Point _pressPosition;
    private Point _dragBoardPosition;
    private Vector _dragGrabOffset;
    private Vector _panLastPosition;
    /// <summary>当前手势的归属指针（触摸/鼠标/手写笔）；非 null 时忽略其它指针的按下。</summary>
    private IPointer? _activePointer;
    private bool _isPointerPressed;
    /// <summary>门拾取模式下的单指针点击手势（不进入拖拽/平移/捏合）。</summary>
    private bool _isDoorPickPress;

    // ── 双指缩放（触摸设备没有滚轮，捏合是唯一顺手的缩放手势） ──
    /// <summary>第一根手指：双指缩放的锚点参照之一。</summary>
    private IPointer? _pinchFirstPointer;
    private Point _pinchFirstPosition;
    /// <summary>第二根手指：必须与 <see cref="SeatingCanvas._pinchFirstPointer"/> 分开记位置，
    /// 否则任一根手指移动都会互相覆盖，两指间距瞬间归零 → 画布缩放跳变（抽搐/消失的根因）。</summary>
    private IPointer? _pinchSecondPointer;
    private Point _pinchSecondPosition;
    /// <summary>双指缩放中：真 = 正在按两根手指的间距缩放。</summary>
    private bool _pinchActive;
    /// <summary>双指手势已识别（期间忽略第三根手指与单指拖拽/点击）。</summary>
    private bool _pinchGestureSeen;
    /// <summary>起点时两指间距（像素；小于 <see cref="MinPinchSpan"/> 时不做比值缩放）。</summary>
    private double _pinchStartSpan;
    /// <summary>起点时的缩放值：目标缩放 = 起点缩放 × (当前间距 / 起点间距)，
    /// 每次都由绝对值算出，不累积误差，也不会因为夹到上下限而卡住。</summary>
    private double _pinchStartZoom = 1;
    /// <summary>双指手势期间的合并后中心点（屏幕坐标）。</summary>
    private Point _pinchLastCenter;

    /// <summary>两指间距低于该值（像素）时比值不稳定，退化为纯平移。</summary>
    private const double MinPinchSpan = 12;

    /// <summary>长按落座后抑制抬手的座位点击（否则会立刻进入交换模式）。</summary>
    private bool _suppressClickOnce;
    private bool _isHoveringSeat;
    private bool _gestureActive;
    private DispatcherTimer? _gestureSettleTimer;

    /// <summary>
    /// 手势期间降级渲染（LOD）：跳过文本与描边，仅绘制填充；
    /// 手势结束后 200ms 恢复完整渲染（WASM 软件渲染下文本是最贵的一环）。
    /// </summary>
    private void BeginGesture()
    {
        if (_gestureActive) return;
        _gestureActive = true;
        InvalidateVisual();
    }

    private void EndGestureSoon()
    {
        _gestureSettleTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _gestureSettleTimer.Stop();
        _gestureSettleTimer.Tick -= OnGestureSettle;
        _gestureSettleTimer.Tick += OnGestureSettle;
        _gestureSettleTimer.Start();
    }

    private void OnGestureSettle(object? sender, EventArgs e)
    {
        _gestureSettleTimer?.Stop();
        _gestureActive = false;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;

        // 触摸/手写笔没有「左键」概念（IsLeftButtonPressed 恒为 false），
        // 必须按指针类型放行，否则点座位/拖座位/平移在触屏上全部失效。
        var isTouch = e.Pointer.Type is PointerType.Touch or PointerType.Pen;
        if (!isTouch && !props.IsLeftButtonPressed) return;

        // 门拾取模式只允许单指针点击（放置/删除）；忽略第二根手指，避免误入捏合。
        if (IsDoorPicking
            && _activePointer is not null
            && !ReferenceEquals(_activePointer, e.Pointer))
        {
            return;
        }

        // 双指（触摸）→ 进入双指缩放，而不是把第二根手指丢掉：
        // 触摸设备上没有滚轮，双指捏合是唯一顺手的放大/缩小手势。
        var isSecondTouch = _activePointer is not null
            && !ReferenceEquals(_activePointer, e.Pointer)
            && _activePointer.Type == PointerType.Touch
            && e.Pointer.Type == PointerType.Touch;
        if (isSecondTouch)
        {
            if (TryStartPinch(e))
            {
                e.Handled = true;
                return;
            }

            // 同一双指组合已经识别过，第二根手指的后续按下/移动不再参与单指状态机
            if (_pinchActive)
            {
                e.Pointer.Capture(this);
                return;
            }
        }

        // 忽略其它指针（鼠标/笔的第二路输入），避免状态机错乱
        if (_activePointer is not null && !ReferenceEquals(_activePointer, e.Pointer))
            return;

        // 长按（Gestures.Holding）需要基类继续处理事件，这里不能再标记 Handled
        base.OnPointerPressed(e);

        // 上一轮手势没收到 Released（例如指针被系统吞掉）：这里清掉残留状态，
        // 否则画布会永久停在「拖动中」，下一次点击也不生效（触摸假死的表现）。
        if (_activePointer is not null)
            ResetPointerState();

        BeginGesture();
        _activePointer = e.Pointer;
        _isPointerPressed = true;

        Focus();
        _pointerPosition = e.GetPosition(this);
        _pressPosition = _pointerPosition;

        if (IsDoorPicking)
        {
            _isDoorPickPress = true;
            e.Pointer.Capture(this);
            return;
        }

        var seat = HitTestSeat(_pointerPosition);
        if (seat is not null && (IsSeatPicking || !seat.IsDisabled))
        {
            _dragSeatId = seat.Id;
            _dragTargetId = null;
            _isDragging = false;
            _dragBoardPosition = ToBoard(_pointerPosition);
            _dragGrabOffset = new Vector(_dragBoardPosition.X - seat.X, _dragBoardPosition.Y - seat.Y);
            if (!IsSeatPicking)
                SelectedSeatId = seat.Id;
            e.Pointer.Capture(this);
            return;
        }

        // 空白处：单指/鼠标平移，触摸端先保持惰性（不进入拖拽判定），
        // 见 OnPointerMoved 中对触摸空白的处理。
        _isPanning = true;
        _panLastPosition = new Vector(_pointerPosition.X, _pointerPosition.Y);
        // 触摸端没有鼠标指针，改游标只是白做，还可能残留成拖动形视觉
        if (!isTouch)
            Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        // 双指缩放：任何一根手指移动都要重新计算缩放与中心平移。
        // 必须放在写 _pointerPosition 之前——单指状态用的 _pointerPosition 一旦被第一根
        // 手指覆盖，两指间距就会算成 0，缩放会瞬间掉到最小再弹回（抖动/会场消失）。
        if (_pinchGestureSeen)
        {
            UpdatePinch(e.Pointer, e.GetPosition(this));
            return;
        }

        // 非当前手势指针（例如第一根手指按着、第二根被忽略时）的移动不能写 _pointerPosition，
        // 否则平移/拖拽会突然拿另一根手指的位置算增量，表现为画面跳一下或漂移。
        if (_activePointer is not null && !ReferenceEquals(e.Pointer, _activePointer))
            return;

        _pointerPosition = e.GetPosition(this);

        // 门拾取模式下不拖拽/平移/切换悬停光标，只等抬手判定是否触发点击。
        if (_isDoorPickPress || IsDoorPicking)
            return;

        // 触摸/手写笔不维护悬停游标（没有悬停态），仅记录位置
        if (e.Pointer.Type is PointerType.Touch or PointerType.Pen && !_isPanning && _dragSeatId is null)
            return;

        if (_isPanning)
        {
            var current = new Vector(_pointerPosition.X, _pointerPosition.Y);
            var delta = current - _panLastPosition;
            _panLastPosition = current;

            // 触摸平移也走阈值：手指刚按下就抖一下不再移动板面，
            // 让「点选名单后点座位」的轻触不会把板面推走。
            if (e.Pointer.Type is PointerType.Touch or PointerType.Pen && !_isDragging)
            {
                if (!PointerGesture.ExceedsThreshold(_pointerPosition, _pressPosition, DragThreshold))
                    return;
                _isDragging = true;
            }

            PanBy(delta);
            return;
        }

        if (_dragSeatId is null)
        {
            var hover = HitTestSeat(_pointerPosition) is not null;
            if (hover != _isHoveringSeat)
            {
                _isHoveringSeat = hover;
                Cursor = hover ? new Cursor(StandardCursorType.Hand) : new Cursor(StandardCursorType.Arrow);
            }
            return;
        }

        if (!IsSeatPicking && !_isDragging
            && PointerGesture.ExceedsThreshold(_pointerPosition, _pressPosition, DragThreshold))
        {
            var seat = FindSeat(_dragSeatId);
            if (seat is null || seat.IsFixed)
            {
                return;
            }
            _isDragging = true;
            if (e.Pointer.Type is not (PointerType.Touch or PointerType.Pen))
                Cursor = new Cursor(StandardCursorType.DragMove);
        }

        if (_isDragging)
        {
            _dragBoardPosition = ToBoard(_pointerPosition);
            var target = HitTestSeat(_pointerPosition);
            _dragTargetId = target is not null && !string.Equals(target.Id, _dragSeatId, StringComparison.Ordinal) && !target.IsDisabled
                ? target.Id
                : null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        // 双指缩放：抬起任一参与的手指即结束手势（另一指继续按着也不再切换成拖拽）
        if (_pinchGestureSeen
            && (ReferenceEquals(e.Pointer, _pinchFirstPointer) || ReferenceEquals(e.Pointer, _activePointer)))
        {
            CancelPinch();
            _isPointerPressed = false;
            e.Pointer.Capture(null);
            EndGestureSoon();
            return;
        }

        // 先记录「已抬起」再分派事件：正常抬起时 Released 先于 CaptureLost
        // （Headless 实测），CompleteGesture 的 finally 已复位状态，随后到达的
        // CaptureLost 会直接返回；_isPointerPressed 只用于判定「仍按下时丢捕获 = 真打断」。
        if (ReferenceEquals(_activePointer, e.Pointer))
            _isPointerPressed = false;

        if (!CompleteGesture(e.Pointer, e.GetPosition(this), isCancel: false))
            return;
        e.Pointer.Capture(null);
        EndGestureSoon();
    }

    /// <summary>
    /// 指针捕获丢失（其它控件抢走捕获、窗口失焦、系统手势接管等）。
    /// 必须清空拖拽/平移状态，否则 _dragSeatId 残留会让画布一直处于「拖动中」，
    /// 看起来就像界面假死（这是触摸拖动后卡住的根因之一）。
    /// </summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        // 双指缩放期间任一根手指丢捕获：同样结束手势，避免缩放卡在半路
        if (_pinchGestureSeen
            && (ReferenceEquals(e.Pointer, _pinchFirstPointer) || ReferenceEquals(e.Pointer, _activePointer)))
        {
            CancelPinch();
            _isPointerPressed = false;
            EndGestureSoon();
            return;
        }

        if (_activePointer is null) return;

        // 只丢了一半：多指/触控板场景下另一根指针抢了捕获，但这一轮手势本身还在，
        // 此时若取消整轮手势，单指点击（按下→抬起之间可能短暂丢捕获）就会丢掉点击。
        if (!ReferenceEquals(_activePointer, e.Pointer)) return;

        // 正常「抬起」也会先释放捕获再收到 Released：此时指针已不再按下，
        // 说明手势已结束，直接复位即可，绝不能取消（否则点击/拖放都收不到）。
        if (!IsPointerDown(e.Pointer))
        {
            ResetPointerState();
            EndGestureSoon();
            return;
        }

        // 指针仍按下却丢了捕获 = 真正的打断，取消这一轮手势并复位状态。
        CompleteGesture(e.Pointer, _pointerPosition, isCancel: true);
        EndGestureSoon();
    }

    /// <summary>
    /// 该指针当前是否仍处于按下状态（鼠标按左键 / 触摸或手写笔接触屏幕）。
    /// Avalonia 12 没有 GetPointerPoint(IPointer) 这类查询 API，
    /// 因此由按下/抬起/取消三条路径自行维护 <see cref="_isPointerPressed"/>。
    /// </summary>
    private bool IsPointerDown(IPointer pointer)
        => ReferenceEquals(_activePointer, pointer) && _isPointerPressed;

    /// <summary>
    /// 结束一次手势：按当前状态分派「放下座位 / 点击座位」，然后无条件清空全部指针状态。
    /// <paramref name="isCancel"/> 为 true 时只清理不派发事件。
    /// </summary>
    /// <returns>是否需要调用方继续处理（例如释放指针捕获）。</returns>
    private bool CompleteGesture(IPointer pointer, Point position, bool isCancel)
    {
        if (!ReferenceEquals(_activePointer, pointer))
            return false;

        try
        {
            if (isCancel)
                return true;

            if (_isDoorPickPress)
            {
                var moved = PointerGesture.ExceedsThreshold(position, _pressPosition, DragThreshold);
                if (!moved && IsDoorPicking)
                    BoardClicked?.Invoke(this, new BoardClickEventArgs(ToBoard(position)));
                return true;
            }

            if (_isPanning)
                return true;

            if (_dragSeatId is { } seatId)
            {
                var seat = FindSeat(seatId);

                if (_isDragging && seat is not null)
                {
                    var target = HitTestSeat(position);
                    var targetId = target is not null
                        && !string.Equals(target.Id, seatId, StringComparison.Ordinal)
                        && !target.IsDisabled
                            ? target.Id
                            : null;

                    SeatDropped?.Invoke(this, new SeatDropEventArgs(seatId, targetId, seat.StudentId, position));
                }
                else
                {
                    // 拾取模式下超过阈值的拖动视为误触，不切换禁用状态
                    var moved = PointerGesture.ExceedsThreshold(position, _pressPosition, DragThreshold);
                    if (!IsSeatPicking || !moved)
                    {
                        if (_suppressClickOnce)
                            _suppressClickOnce = false;
                        else
                            SeatClicked?.Invoke(this, new SeatEventArgs(seatId, seat));
                    }
                }
            }

            return true;
        }
        finally
        {
            ResetPointerState();
        }
    }

    /// <summary>无条件清空拖拽/平移/指针状态（幂等，可安全重复调用）。</summary>
    private void ResetPointerState()
    {
        _dragSeatId = null;
        _dragTargetId = null;
        _isDragging = false;
        _isPanning = false;
        _dragBoardPosition = default;
        _dragGrabOffset = default;
        _activePointer = null;
        _isPointerPressed = false;
        _isDoorPickPress = false;
        _pinchFirstPointer = null;
        _pinchSecondPointer = null;
        _pinchSecondPosition = default;
        _pinchActive = false;
        _pinchGestureSeen = false;
        _pinchStartZoom = 1;
        _suppressClickOnce = false;
        Cursor = new Cursor(StandardCursorType.Arrow);
        InvalidateVisual();
    }

    // ─────────────── 双指缩放 ───────────────

    /// <summary>
    /// 第二根手指按下：识别为双指缩放手势，并放弃已经在进行的单指拖拽/平移。
    /// 触摸屏上没有滚轮，捏合缩放是唯一的缩放入口。
    /// </summary>
    private bool TryStartPinch(PointerPressedEventArgs e)
    {
        if (_activePointer is null) return false;

        // 已经在双指手势中：第三根手指既不能重新取基线，也不能参与计算，
        // 否则捏合会被「重启」，两指间距按错的两根手指算，画面同样会跳。
        if (_pinchGestureSeen) return false;

        // 第一根手指可能已经超过拖拽阈值（触摸抖动 4px 就会发生）：
        // 这里必须让捏合接管并取消拖拽，否则双指缩放会被误判为「拖动中」而直接失效。
        _pinchFirstPointer = _activePointer;
        _pinchFirstPosition = _pointerPosition;
        _pinchGestureSeen = true;

        // 丢掉单指阶段的拖拽/平移状态，防止捏合时座位跟着跑
        _dragSeatId = null;
        _dragTargetId = null;
        _isDragging = false;
        _isPanning = false;

        _activePointer = e.Pointer;
        _isPointerPressed = true;

        var second = e.GetPosition(this);
        _pinchSecondPointer = e.Pointer;
        _pinchSecondPosition = second;
        _pinchStartSpan = Distance(_pinchFirstPosition, second);
        _pinchStartZoom = Zoom;
        _pinchLastCenter = Midpoint(_pinchFirstPosition, second);
        _pinchActive = _pinchStartSpan >= MinPinchSpan;

        e.Pointer.Capture(this);
        BeginGesture();
        return true;
    }

    /// <summary>
    /// 双指移动：按两指间距的比例缩放（以两指中心为锚点），中心位移同时平移板面。
    /// 每根手指各记各的位置：任意一根移动都不能改写另一根的位置，
    /// 否则间距会瞬间归零，缩放随之跳变（表现为会场抽搐、甚至缩到看不见）。
    /// </summary>
    private void UpdatePinch(IPointer pointer, Point position)
    {
        if (ReferenceEquals(pointer, _pinchFirstPointer))
        {
            _pinchFirstPosition = position;
        }
        else if (ReferenceEquals(pointer, _pinchSecondPointer))
        {
            _pinchSecondPosition = position;
        }
        else
        {
            // 第三根手指或已结束指针的残留移动：不参与双指计算
            return;
        }

        var span = Distance(_pinchFirstPosition, _pinchSecondPosition);
        var center = Midpoint(_pinchFirstPosition, _pinchSecondPosition);

        if (!_pinchActive)
        {
            if (span < MinPinchSpan)
            {
                // 两指太近，比值不稳定：只跟随中心点平移
                PanBy(center - _pinchLastCenter);
                _pinchLastCenter = center;
                return;
            }

            _pinchStartSpan = span;
            _pinchStartZoom = Zoom;
            _pinchLastCenter = center;
            _pinchActive = true;
            InvalidateVisual();
            return;
        }

        // 间距塌缩（两指重合/事件丢帧）：重新取基线，绝不拿接近 0 的比值去缩放
        if (span < MinPinchSpan || _pinchStartSpan < MinPinchSpan)
        {
            _pinchStartSpan = Math.Max(span, MinPinchSpan);
            _pinchStartZoom = Zoom;
            _pinchLastCenter = center;
            return;
        }

        // 目标缩放由「起点缩放 × 间距比」算出，属于绝对值而不是逐帧增量：
        // 缩放上下限把目标夹住后，手指合拢时能立刻正确回落，不会卡在上限。
        var targetZoom = Math.Clamp(_pinchStartZoom * (span / _pinchStartSpan), MinZoom, MaxZoom);
        var delta = targetZoom / Zoom;
        if (Math.Abs(delta - 1) > 1e-4)
            ZoomAt(delta, center);

        PanBy(center - _pinchLastCenter);
        _pinchLastCenter = center;
    }

    /// <summary>双指手势结束（抬手 / 捕获丢失 / 被系统打断）：清空双指状态。</summary>
    private void CancelPinch()
    {
        _pinchFirstPointer = null;
        _pinchActive = false;
        _pinchGestureSeen = false;
        ResetPointerState();
    }

    private static double Distance(Point a, Point b)
        => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static Point Midpoint(Point a, Point b)
        => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        BeginGesture();
        var position = e.GetPosition(this);

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ZoomAt(e.Delta.Y > 0 ? 1.1 : 1 / 1.1, position);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            PanBy(new Vector(e.Delta.Y * 48, 0));
        }
        else
        {
            PanBy(new Vector(e.Delta.X * 48, e.Delta.Y * 48));
        }

        e.Handled = true;
        EndGestureSoon();
    }

}
