using System;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using SeatFlow.Core.DomainServices;
using SeatFlow.Presentation.Avalonia.Tokens;

namespace SeatFlow.Presentation.Avalonia.Controls;

/// <summary>判定分桌尺本次划选不可用的原因。</summary>
public enum DeskRulerEditError
{
    /// <summary>单桌超过 6 列。</summary>
    TooWide,

    /// <summary>选区包含已经划入桌组的列。</summary>
    AssignedColumns,
}

/// <summary>分桌尺提交结果：成功时携带新桌组，失败时携带拒绝原因。</summary>
public sealed record DeskRulerCommit(GridDeskGrouping? Grouping, DeskRulerEditError? Error);

/// <summary>
/// 「同桌分组」分桌尺：每列一格，连续格合并为一桌。
/// <para>
/// 交互：鼠标按住拖动、触屏长按后拖动划出区间；未分配格也可依次点击两端成桌；
/// 点击已经划分的桌组会解除该桌。所有行共用同一套按列分组。
/// </para>
/// </summary>
public sealed class DeskRulerControl : Control
{
    private const double MinCellWidth = 30;
    private const double RulerHeight = 70;
    private const double BlockTop = 7;
    private const double BlockHeight = 28;
    private const double BaselineY = 44;
    private const double DragThreshold = 4;

    public static readonly StyledProperty<int> ColumnCountProperty =
        AvaloniaProperty.Register<DeskRulerControl, int>(nameof(ColumnCount), 8);

    public static readonly StyledProperty<GridDeskGrouping?> DeskGroupingProperty =
        AvaloniaProperty.Register<DeskRulerControl, GridDeskGrouping?>(
            nameof(DeskGrouping), defaultBindingMode: BindingMode.OneWay);

    public static readonly StyledProperty<ICommand?> CommitCommandProperty =
        AvaloniaProperty.Register<DeskRulerControl, ICommand?>(nameof(CommitCommand));

    private static readonly Typeface RulerTypeface = new(FontFamily.Default);

    private IPointer? _activePointer;
    private bool _isPointerPressed;
    private bool _isTouch;
    private bool _gestureCancelled;
    private bool _longPressTriggered;
    private bool _rangeDragActive;
    private bool _suppressClick;
    private Point _pressPoint;
    private int _pressColumn;
    private int? _anchorColumn;
    private int? _dragStartColumn;
    private int? _dragEndColumn;
    private int _keyboardColumn = 1;
    private DispatcherTimer? _holdTimer;

    static DeskRulerControl()
    {
        AffectsRender<DeskRulerControl>(ColumnCountProperty, DeskGroupingProperty);
        FocusableProperty.OverrideDefaultValue<DeskRulerControl>(true);
    }

    public DeskRulerControl()
    {
        ClipToBounds = false;
        Cursor = new Cursor(StandardCursorType.Hand);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) =>
        {
            if (!_isPointerPressed && !_rangeDragActive)
                ClearSelection();
            InvalidateVisual();
        };
    }

    /// <summary>分桌尺显示的列数。</summary>
    public int ColumnCount
    {
        get => GetValue(ColumnCountProperty);
        set => SetValue(ColumnCountProperty, value);
    }

    /// <summary>当前桌组（可包含未分配列）。</summary>
    public GridDeskGrouping? DeskGrouping
    {
        get => GetValue(DeskGroupingProperty);
        set => SetValue(DeskGroupingProperty, value);
    }

    /// <summary>提交新桌组或拒绝原因的命令，参数为 <see cref="DeskRulerCommit"/>。</summary>
    public ICommand? CommitCommand
    {
        get => GetValue(CommitCommandProperty);
        set => SetValue(CommitCommandProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        int columns = Math.Max(1, ColumnCount);
        double sidePadding = ResolveDouble("SfSpace3", 12);
        double requiredWidth = (sidePadding * 2) + (columns * MinCellWidth);
        double width = !double.IsInfinity(availableSize.Width) && availableSize.Width > requiredWidth
            ? availableSize.Width
            : requiredWidth;
        return new Size(width, RulerHeight);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ColumnCountProperty || change.Property == DeskGroupingProperty)
        {
            CancelPointerGesture();
            ClearSelection();
            _keyboardColumn = Math.Clamp(_keyboardColumn, 1, Math.Max(1, ColumnCount));
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        DrawRuler(context);
    }

    private void DrawRuler(DrawingContext context)
    {
        var grouping = DeskGrouping;
        int columns = ColumnCount;
        double sidePadding = ResolveDouble("SfSpace3", 12);
        double textSize = ResolveDouble("SfFontXs", 11);
        double radiusSm = ResolveRadius("SfRadiusSm", 5);
        double radiusXs = ResolveRadius("SfRadiusXs", 3);
        double left = sidePadding;
        double right = Bounds.Width - sidePadding;
        if (grouping is null || columns <= 0 || right <= left)
            return;

        double cellWidth = (right - left) / columns;
        var accent = ResolveBrush("SfAccentBrush", Brushes.DodgerBlue);
        var accentSoft = ResolveBrush("SfAccentSoftBrush", Brushes.LightBlue);
        var surface = ResolveBrush("SfSurface2Brush", Brushes.Gainsboro);
        var border = ResolveBrush("SfBorderBrush", Brushes.Gray);
        var borderStrong = ResolveBrush("SfBorderStrongBrush", Brushes.DimGray);
        var text = ResolveBrush("SfTextDimBrush", Brushes.DimGray);
        var danger = ResolveBrush("SfDangerBrush", Brushes.Firebrick);
        var dangerSoft = ResolveBrush("SfDangerSoftBrush", Brushes.MistyRose);

        // 未分配的列以虚线格单独显示；已划分区域按整桌色块显示
        for (int column = 1; column <= columns; column++)
        {
            if (grouping.GetDeskNumber(column) != 0)
                continue;

            var cell = new Rect(
                left + ((column - 1) * cellWidth) + 1,
                BlockTop,
                Math.Max(1, cellWidth - 2),
                BlockHeight);
            context.DrawRectangle(
                surface,
                new Pen(border, 1, new DashStyle([3, 3], 0)),
                cell,
                radiusXs,
                radiusXs);
        }

        foreach (var span in grouping.GetDeskSpans())
        {
            double x = left + ((span.StartColumn - 1) * cellWidth);
            double width = (span.Width * cellWidth) - 2;
            if (width <= 0)
                continue;
            context.DrawRectangle(
                accentSoft,
                new Pen(accent, 1),
                new Rect(x + 1, BlockTop, width, BlockHeight),
                radiusSm,
                radiusSm);
        }

        DrawSelection(context, grouping, left, cellWidth);

        var baselinePen = new Pen(borderStrong, 1.5);
        context.DrawLine(baselinePen, new Point(left, BaselineY), new Point(right, BaselineY));
        for (int column = 1; column <= columns; column++)
        {
            double center = left + ((column - 0.5) * cellWidth);
            double tickX = left + ((column - 1) * cellWidth);
            context.DrawLine(
                baselinePen,
                new Point(tickX, BaselineY),
                new Point(tickX, BaselineY + (column == 1 ? 8 : 5)));

            if (cellWidth >= 18)
            {
                var label = new FormattedText(
                    column.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    RulerTypeface,
                    textSize,
                    text);
                context.DrawText(label, new Point(center - (label.Width / 2), BaselineY + 10));
            }
        }
        context.DrawLine(baselinePen, new Point(right, BaselineY), new Point(right, BaselineY + 8));

        if (IsFocused && _keyboardColumn >= 1 && _keyboardColumn <= columns)
        {
            double x = left + ((_keyboardColumn - 1) * cellWidth);
            context.DrawRectangle(
                null,
                new Pen(accent, 1.5, new DashStyle([2, 2], 0)),
                new Rect(x + 2, BlockTop - 3, Math.Max(1, cellWidth - 4), BlockHeight + 6),
                radiusXs,
                radiusXs);
        }
    }

    private void DrawSelection(
        DrawingContext context,
        GridDeskGrouping grouping,
        double left,
        double cellWidth)
    {
        int? start = null;
        int? end = null;
        if (_rangeDragActive)
        {
            start = _dragStartColumn;
            end = _dragEndColumn;
        }
        else if (_anchorColumn is { } anchor)
        {
            start = anchor;
            end = anchor;
        }

        if (start is null || end is null)
            return;

        int from = Math.Min(start.Value, end.Value);
        int to = Math.Max(start.Value, end.Value);
        var error = ValidateRange(grouping, from, to);
        var brush = error is null
            ? ResolveBrush("SfAccentBrush", Brushes.DodgerBlue)
            : ResolveBrush("SfDangerBrush", Brushes.Firebrick);
        var fill = error is null
            ? null
            : ResolveBrush("SfDangerSoftBrush", Brushes.MistyRose);

        double x = left + ((from - 1) * cellWidth) + 2;
        double width = Math.Max(1, (to - from + 1) * cellWidth - 4);
        context.DrawRectangle(
            fill,
            new Pen(brush, 2, new DashStyle([4, 3], 0)),
            new Rect(x, BlockTop - 2, width, BlockHeight + 4),
            ResolveRadius("SfRadiusSm", 5),
            ResolveRadius("SfRadiusSm", 5));
    }

    private IBrush ResolveBrush(string key, IBrush fallback)
        => this.TryFindResource(key, out var value) && value is IBrush brush ? brush : fallback;

    private double ResolveDouble(string key, double fallback)
        => this.TryFindResource(key, out var value) && value is double number ? number : fallback;

    private double ResolveRadius(string key, double fallback)
        => this.TryFindResource(key, out var value) && value is CornerRadius radius
            ? radius.TopLeft
            : fallback;

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        bool isTouch = e.Pointer.Type == PointerType.Touch;
        bool isPen = e.Pointer.Type == PointerType.Pen;
        if (!isTouch && !isPen && !point.Properties.IsLeftButtonPressed)
            return;

        var pressPoint = e.GetPosition(this);
        int? pressColumn = ColumnAt(pressPoint);
        if (pressColumn is null)
            return;

        if (_activePointer is not null)
            CancelPointerGesture();

        Focus();
        _activePointer = e.Pointer;
        _isPointerPressed = true;
        _isTouch = isTouch;
        _gestureCancelled = false;
        _longPressTriggered = false;
        _rangeDragActive = false;
        _suppressClick = false;
        _pressPoint = pressPoint;
        _pressColumn = pressColumn.Value;
        _keyboardColumn = _pressColumn;

        if (isTouch)
        {
            StartHoldTimer();
            return;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isPointerPressed || !ReferenceEquals(_activePointer, e.Pointer))
            return;

        var point = e.GetPosition(this);
        bool movedEnough = PointerGesture.ExceedsThreshold(point, _pressPoint, DragThreshold);

        if (_isTouch && !_longPressTriggered)
        {
            if (movedEnough)
            {
                StopHoldTimer();
                _gestureCancelled = true;
            }
            return;
        }

        if (!_rangeDragActive)
        {
            if (!movedEnough)
                return;

            if (_suppressClick)
            {
                e.Handled = true;
                return;
            }

            if (!IsUnassigned(_pressColumn))
            {
                _suppressClick = true;
                e.Handled = true;
                return;
            }

            _anchorColumn = null;
            _rangeDragActive = true;
            _dragStartColumn = _pressColumn;
            _dragEndColumn = _pressColumn;
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
        }

        int? column = ColumnAt(point, clamp: true);
        if (column is { } current && _dragEndColumn != current)
        {
            _dragEndColumn = current;
            InvalidateVisual();
        }
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isPointerPressed || !ReferenceEquals(_activePointer, e.Pointer))
            return;

        StopHoldTimer();
        bool handled = false;
        if (!_gestureCancelled)
        {
            if (_rangeDragActive)
            {
                int start = _dragStartColumn ?? _pressColumn;
                int end = _dragEndColumn ?? start;
                CommitRange(start, end);
                handled = true;
            }
            else if (!_suppressClick && !_longPressTriggered)
            {
                HandleClick(_pressColumn);
                handled = true;
            }
        }

        ResetPointerState();
        e.Handled = handled;
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_isPointerPressed)
            CancelPointerGesture();
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int columns = Math.Max(1, ColumnCount);
        switch (e.Key)
        {
            case Key.Left:
                _keyboardColumn = Math.Clamp(_keyboardColumn - 1, 1, columns);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Right:
                _keyboardColumn = Math.Clamp(_keyboardColumn + 1, 1, columns);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Space:
                HandleClick(_keyboardColumn);
                e.Handled = true;
                break;
            case Key.Escape:
                ClearSelection();
                InvalidateVisual();
                e.Handled = true;
                break;
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        CancelPointerGesture();
    }

    private void HandleClick(int column)
    {
        var grouping = DeskGrouping;
        if (grouping is null || column < 1 || column > ColumnCount)
            return;

        if (grouping.GetDeskNumber(column) != 0)
        {
            ClearSelection();
            Publish(grouping.UnassignDeskAtColumn(column), null);
            return;
        }

        if (_anchorColumn is null)
        {
            _anchorColumn = column;
            InvalidateVisual();
            return;
        }

        int start = _anchorColumn.Value;
        ClearSelection();
        CommitRange(start, column);
    }

    private void CommitRange(int start, int end)
    {
        var grouping = DeskGrouping;
        if (grouping is null)
            return;

        int from = Math.Min(start, end);
        int to = Math.Max(start, end);
        var error = ValidateRange(grouping, from, to);
        if (error is { } rejection)
        {
            Publish(null, rejection);
            return;
        }

        Publish(grouping.AssignDeskRange(from, to), null);
    }

    private DeskRulerEditError? ValidateRange(GridDeskGrouping grouping, int start, int end)
    {
        if (end - start + 1 > GridDeskGrouping.MaxColumnsPerDesk)
            return DeskRulerEditError.TooWide;
        if (!grouping.CanAssignDeskRange(start, end))
            return DeskRulerEditError.AssignedColumns;
        return null;
    }

    private void Publish(GridDeskGrouping? grouping, DeskRulerEditError? error)
    {
        var command = CommitCommand;
        if (command is null)
            return;
        var commit = new DeskRulerCommit(grouping, error);
        if (command.CanExecute(commit))
            command.Execute(commit);
    }

    private bool IsUnassigned(int column) => DeskGrouping?.GetDeskNumber(column) == 0;

    private int? ColumnAt(Point point, bool clamp = false)
    {
        int columns = ColumnCount;
        if (columns <= 0)
            return null;
        double sidePadding = ResolveDouble("SfSpace3", 12);
        double left = sidePadding;
        double right = Bounds.Width - sidePadding;
        if (right <= left)
            return null;
        if (!clamp && (point.X < left || point.X > right))
            return null;

        double x = Math.Clamp(point.X, left, right - 0.001);
        int column = (int)((x - left) / (right - left) * columns) + 1;
        return Math.Clamp(column, 1, columns);
    }

    private void StartHoldTimer()
    {
        StopHoldTimer();
        _holdTimer = new DispatcherTimer { Interval = MotionTokens.Hold };
        _holdTimer.Tick += OnHoldTimerTick;
        _holdTimer.Start();
    }

    private void OnHoldTimerTick(object? sender, EventArgs e)
    {
        StopHoldTimer();
        if (!_isPointerPressed || _gestureCancelled)
            return;

        _longPressTriggered = true;
        if (!IsUnassigned(_pressColumn))
        {
            _suppressClick = true;
            return;
        }

        _anchorColumn = null;
        _rangeDragActive = true;
        _dragStartColumn = _pressColumn;
        _dragEndColumn = _pressColumn;
        _activePointer?.Capture(this);
        InvalidateVisual();
    }

    private void StopHoldTimer()
    {
        if (_holdTimer is null)
            return;
        _holdTimer.Tick -= OnHoldTimerTick;
        _holdTimer.Stop();
        _holdTimer = null;
    }

    private void ClearSelection()
    {
        _anchorColumn = null;
        _dragStartColumn = null;
        _dragEndColumn = null;
    }

    private void CancelPointerGesture()
    {
        StopHoldTimer();
        ResetPointerState();
        _rangeDragActive = false;
        _longPressTriggered = false;
        _gestureCancelled = false;
        _suppressClick = false;
        ClearSelection();
        InvalidateVisual();
    }

    private void ResetPointerState()
    {
        _activePointer = null;
        _isPointerPressed = false;
        _isTouch = false;
        _rangeDragActive = false;
        _longPressTriggered = false;
        _gestureCancelled = false;
        _suppressClick = false;
        _dragStartColumn = null;
        _dragEndColumn = null;
    }
}
