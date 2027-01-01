using SeatFlow.Core.Models;
using SeatFlow.Core.Workspace;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SeatFlow.Core.Strategies;

/// <summary>
/// 整排移动方向。向前=行号减小，向后=行号增大；左=列号减小，右=列号增大。
/// </summary>
public enum RowShiftDirection
{
    /// <summary>向前：行号减小。</summary>
    Forward,
    /// <summary>向后：行号增大。</summary>
    Backward,
    /// <summary>斜前左：行号减小、列号减小。</summary>
    DiagonalForwardLeft,
    /// <summary>斜前右：行号减小、列号增大。</summary>
    DiagonalForwardRight,
    /// <summary>斜后左：行号增大、列号减小。</summary>
    DiagonalBackwardLeft,
    /// <summary>斜后右：行号增大、列号增大。</summary>
    DiagonalBackwardRight
}

/// <summary>
/// 整排移动的会场支持判定。UI、Application 与策略内部共用同一规则。
/// </summary>
public static class RowShiftSupport
{
    /// <summary>非 Grid 会场的统一提示文案（Application 与策略失败结果共用）。</summary>
    public const string UnsupportedLayoutMessage =
        "整排移动仅支持 Grid 会场，请切换会场或关闭整排移动策略。";

    /// <summary>所有座位都是 GridSeat（空集合视为支持，交给上层决定是否需要生成）。</summary>
    public static bool IsGridOnlySeats(IReadOnlyCollection<Seat> seats)
    {
        ArgumentNullException.ThrowIfNull(seats);
        return seats.All(s => s is GridSeat);
    }

    /// <summary>会场元数据与座位类型都支持整排移动；元数据缺失时仅按座位类型判定。</summary>
    public static bool IsSupportedLayout(LayoutMetadata? metadata, IReadOnlyCollection<Seat> seats)
    {
        ArgumentNullException.ThrowIfNull(seats);
        return (metadata is null || metadata is GridLayoutMetadata) && IsGridOnlySeats(seats);
    }

    /// <summary>无已保存会场（request-only）时按请求布局类型与生成的座位判定。</summary>
    public static bool IsSupportedRequest(LayoutType layoutType, IReadOnlyCollection<Seat> seats)
    {
        ArgumentNullException.ThrowIfNull(seats);
        return layoutType == LayoutType.Grid && IsGridOnlySeats(seats);
    }
}

/// <summary>
/// 整排移动策略（Priority=90，在固定座位之后执行）。
/// 以同会场、同名单的最近已保存排座结果为基准，把学生按方向整排循环移动。
/// 未找到可用基准时纯随机生成初始排座，并在工作区记录首次初始化事实。
/// 仅支持 Grid 会场；不依赖 RandomFill 的依赖策略。
/// </summary>
public class RowShiftStrategy(
    RowShiftStrategy.RowShiftConfiguration config,
    ILogger<RowShiftStrategy>? logger = null,
    Random? random = null) : ISeatingStrategy
{
    private readonly RowShiftConfiguration _config = config ?? throw new ArgumentNullException(nameof(config));
    private readonly ILogger<RowShiftStrategy> _logger = logger ?? NullLogger<RowShiftStrategy>.Instance;
    private readonly Random _random = random ?? new Random();

    /// <summary>使用默认配置创建实例。</summary>
    public RowShiftStrategy() : this(new RowShiftConfiguration()) { }

    /// <summary>策略 ID 常量。</summary>
    public const string StrategyId = "RowShift";

    /// <summary>策略展示名称。</summary>
    public const string DisplayNameConst = "整排移动";

    /// <summary>未找到可用基准时的警告消息键（UI 使用结构化 Bootstrap 事实判断，不依赖本键）。</summary>
    public const string BootstrapMessageKey = "RowShift_Bootstrapped";

    /// <summary>互斥冲突被跳过时的警告消息键。</summary>
    public const string ConflictAutoDisabledMessageKey = "RowShift_ConflictAutoDisabled";

    /// <inheritdoc />
    public string Id => StrategyId;

    /// <inheritdoc />
    public string Name => StrategyId;

    /// <summary>执行优先级：90（固定座位 100 之后、其它填座策略之前）。</summary>
    public int Priority { get; set; } = 90;

    /// <inheritdoc />
    public bool IsEnabled { get; set; }

    /// <summary>获取策略配置对象，供 Application 层读取和修改配置参数。</summary>
    public RowShiftConfiguration Config => _config;

    /// <inheritdoc />
    public Task<StrategyExecutionResult> ExecuteAsync(
        SeatingWorkspace workspace,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        cancellationToken.ThrowIfCancellationRequested();

        var allSeats = workspace.FindSeats(_ => true).ToList();
        var gridSeats = allSeats.OfType<GridSeat>().ToList();
        if (!RowShiftSupport.IsGridOnlySeats(allSeats))
        {
            var message = RowShiftSupport.UnsupportedLayoutMessage;
            _logger.LogWarning("RowShift：{Message}", message);
            return Task.FromResult(new StrategyExecutionResult { Success = false, Message = message });
        }

        var hasBase = workspace.Context.PreviousSeatIds is not null
            && workspace.Context.PreviousAssignments is not null;
        if (!hasBase)
        {
            Bootstrap(workspace);
            return Task.FromResult(new StrategyExecutionResult { Success = true });
        }

        ExecuteShift(
            workspace,
            gridSeats,
            workspace.Context.PreviousSeatIds!,
            workspace.Context.PreviousAssignments!,
            cancellationToken);
        return Task.FromResult(new StrategyExecutionResult { Success = true });
    }

    /// <summary>
    /// 首次没有可用基准：纯随机填充固定座位之外的当前空座。
    /// 不运行任何依赖策略（同桌/性别等仍只在 RandomFill 启用时生效）。
    /// </summary>
    private void Bootstrap(SeatingWorkspace workspace)
    {
        var emptySeats = workspace.GetEmptySeats().ToList();
        var assignedIds = workspace.BuildSeatingPlan().Assignments.Values.ToHashSet(StringComparer.Ordinal);
        var unassignedStudents = workspace.Students
            .Where(s => !assignedIds.Contains(s.Id))
            .ToList();

        Shuffle(unassignedStudents);
        Shuffle(emptySeats);

        int assignCount = Math.Min(unassignedStudents.Count, emptySeats.Count);
        for (int i = 0; i < assignCount; i++)
        {
            workspace.TryAssignSeat(
                emptySeats[i].Id,
                unassignedStudents[i].Id,
                out _);
        }

        workspace.LogWarning(
            Id,
            DisplayNameConst,
            BootstrapMessageKey);
        workspace.MarkStrategyBootstrapped(Id);

        _logger.LogInformation(
            "RowShift 无可用基准，已随机初始化 {Assigned} 名学生",
            assignCount);
    }

    /// <summary>
    /// 有基准时按方向在 Grid 逻辑范围上建立位移轨道，剔除固定/缺座/新增座位后形成闭合循环。
    /// </summary>
    private void ExecuteShift(
        SeatingWorkspace workspace,
        List<GridSeat> currentGridSeats,
        IReadOnlyCollection<string> baseSeatIds,
        IReadOnlyDictionary<string, string> baseAssignments,
        CancellationToken cancellationToken)
    {
        var currentSeatIdSet = currentGridSeats.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var studentIds = workspace.Students.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var assignedIds = workspace.BuildSeatingPlan().Assignments.Values.ToHashSet(StringComparer.Ordinal);

        int newSeatCount = currentSeatIdSet.Count(id => !baseSeatIds.Contains(id));
        int missingSeatCount = baseSeatIds.Count(id => !currentSeatIdSet.Contains(id));
        int baseStudentCount = baseAssignments.Values.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).Count();
        int newStudentCount = studentIds.Count(id => !baseAssignments.Values.Contains(id));
        int removedStudentCount = baseAssignments.Values
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .Count(id => !studentIds.Contains(id));

        if (newSeatCount > 0)
            workspace.LogWarning(Id, DisplayNameConst, "RowShift_NewSeats", newSeatCount);
        if (missingSeatCount > 0)
            workspace.LogWarning(Id, DisplayNameConst, "RowShift_MissingSeats", missingSeatCount);
        if (newStudentCount > 0 || removedStudentCount > 0)
            workspace.LogWarning(Id, DisplayNameConst, "RowShift_RosterChanged", newStudentCount, removedStudentCount);

        // 只有「当前存在、基准中也存在、当前未固定且可分配」的座位参与循环。
        var eligibleSeats = currentGridSeats
            .Where(s => baseSeatIds.Contains(s.Id) && !s.IsFixed && s.IsAvailable)
            .ToList();
        var eligibleIds = eligibleSeats.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        // 基准中的学生：按 ID 匹配；当前已固定到别处的学生不再参与移动，避免重复分配。
        var sourceBySeat = new Dictionary<string, string>(StringComparer.Ordinal);
        var seenSourceStudents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (seatId, studentId) in baseAssignments)
        {
            if (!eligibleIds.Contains(seatId)) continue;
            if (!studentIds.Contains(studentId)) continue;
            if (assignedIds.Contains(studentId)) continue;
            if (!seenSourceStudents.Add(studentId))
            {
                workspace.LogWarning(Id, DisplayNameConst, "RowShift_DuplicateSource", studentId);
                continue;
            }

            sourceBySeat[seatId] = studentId;
        }

        if (eligibleSeats.Count == 0)
        {
            workspace.LogWarning(Id, DisplayNameConst, "RowShift_NoMovableSeats");
            LogUnseatedBaseStudents(workspace, baseAssignments, studentIds);
            _logger.LogInformation("RowShift：没有可参与循环的座位，跳过移动");
            return;
        }

        var (rowStep, columnStep) = ResolveVector();
        int rows = workspace.Context.GridRows ?? currentGridSeats.Max(s => s.Row);
        int columns = workspace.Context.GridColumns ?? currentGridSeats.Max(s => s.Column);
        if (rows <= 0 || columns <= 0)
        {
            workspace.LogWarning(Id, DisplayNameConst, "RowShift_NoMovableSeats");
            LogUnseatedBaseStudents(workspace, baseAssignments, studentIds);
            return;
        }

        var coordinateToSeat = new Dictionary<(int Row, int Column), GridSeat>();
        foreach (var seat in eligibleSeats)
            coordinateToSeat.TryAdd((seat.Row, seat.Column), seat);

        var visited = new bool[rows, columns];
        int movedCount = 0;
        for (int row = 1; row <= rows; row++)
        {
            for (int column = 1; column <= columns; column++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (visited[row - 1, column - 1]) continue;

                var orbit = new List<GridSeat>();
                int currentRow = row;
                int currentColumn = column;
                while (!visited[currentRow - 1, currentColumn - 1])
                {
                    visited[currentRow - 1, currentColumn - 1] = true;
                    if (coordinateToSeat.TryGetValue((currentRow, currentColumn), out var seat))
                        orbit.Add(seat);

                    currentRow = Wrap(currentRow + rowStep, rows);
                    currentColumn = Wrap(currentColumn + columnStep, columns);
                }

                if (orbit.Count == 0) continue;

                for (int i = 0; i < orbit.Count; i++)
                {
                    var sourceSeat = orbit[i];
                    var targetSeat = orbit[(i + 1) % orbit.Count];
                    if (!sourceBySeat.TryGetValue(sourceSeat.Id, out var studentId))
                        continue;

                    if (workspace.TryAssignSeat(targetSeat.Id, studentId, out var error))
                    {
                        // 轨道上只剩一个可用座位时原地保留（不视为移位，但学生仍留在该座位）。
                        if (!string.Equals(sourceSeat.Id, targetSeat.Id, StringComparison.Ordinal))
                            movedCount++;
                    }
                    else
                    {
                        workspace.LogWarning(
                            Id,
                            DisplayNameConst,
                            "RowShift_AssignmentFailed",
                            studentId,
                            targetSeat.Id,
                            error);
                    }
                }
            }
        }

        if (movedCount == 0)
            workspace.LogWarning(Id, DisplayNameConst, "RowShift_NoMovement");
        else
            workspace.LogInfo(Id, DisplayNameConst, "RowShift_Applied", movedCount);
        LogUnseatedBaseStudents(workspace, baseAssignments, studentIds);

        _logger.LogInformation(
            "RowShift 完成：基准学生 {BaseStudents} 名，实际移动 {Moved} 名，新座位 {NewSeats} 个，缺失座位 {MissingSeats} 个",
            baseStudentCount,
            movedCount,
            newSeatCount,
            missingSeatCount);
    }

    /// <summary>
    /// 上一份结果中有学生当前未能安排座位（原座位缺失、禁用或已固定给他人）时告警。
    /// </summary>
    private void LogUnseatedBaseStudents(
        SeatingWorkspace workspace,
        IReadOnlyDictionary<string, string> baseAssignments,
        IReadOnlySet<string> studentIds)
    {
        var assignedIds = workspace.BuildSeatingPlan().Assignments.Values.ToHashSet(StringComparer.Ordinal);
        int count = baseAssignments.Values
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .Count(id => studentIds.Contains(id) && !assignedIds.Contains(id));
        if (count > 0)
        {
            workspace.LogWarning(
                Id,
                DisplayNameConst,
                "RowShift_UnseatedStudents",
                count);
        }
    }

    /// <summary>把方向 + 参数转换为一次移动的行/列总位移。</summary>
    private (int RowStep, int ColumnStep) ResolveVector()
    {
        int rowCount = Math.Max(1, _config.RowCount);
        int columnCount = Math.Max(1, _config.DiagonalColumnCount);

        return _config.Direction switch
        {
            RowShiftDirection.Forward => (-rowCount, 0),
            RowShiftDirection.Backward => (rowCount, 0),
            RowShiftDirection.DiagonalForwardLeft => (-rowCount, -columnCount),
            RowShiftDirection.DiagonalForwardRight => (-rowCount, columnCount),
            RowShiftDirection.DiagonalBackwardLeft => (rowCount, -columnCount),
            RowShiftDirection.DiagonalBackwardRight => (rowCount, columnCount),
            _ => (-rowCount, 0)
        };
    }

    private static int Wrap(int value, int max)
    {
        int result = (value - 1) % max;
        return (result < 0 ? result + max : result) + 1;
    }

    private void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = _random.Next(i + 1);
            (list[j], list[i]) = (list[i], list[j]);
        }
    }

    /// <inheritdoc />
    public ValidationResult ValidateConfiguration()
    {
        if (!Enum.IsDefined(_config.Direction))
            return new ValidationResult { IsValid = false, Error = "Direction is invalid." };
        if (_config.RowCount < 1)
            return new ValidationResult { IsValid = false, Error = "RowCount must be at least 1." };
        if (_config.DiagonalColumnCount < 1)
            return new ValidationResult { IsValid = false, Error = "DiagonalColumnCount must be at least 1." };
        return new ValidationResult { IsValid = true };
    }

    /// <summary>
    /// 整排移动策略配置。
    /// </summary>
    public class RowShiftConfiguration
    {
        /// <summary>移动方向。</summary>
        public RowShiftDirection Direction { get; set; } = RowShiftDirection.Forward;

        /// <summary>一次移动的排数位移（正整数）。</summary>
        public int RowCount { get; set; } = 1;

        /// <summary>斜移时的列数位移（正整数；非斜移方向忽略）。</summary>
        public int DiagonalColumnCount { get; set; } = 1;
    }
}
