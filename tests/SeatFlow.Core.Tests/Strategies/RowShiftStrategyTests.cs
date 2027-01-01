namespace SeatFlow.Core.Tests.Strategies;

public class RowShiftStrategyTests
{
    private const int GridRows = 3;
    private const int GridColumns = 2;

    private static List<GridSeat> CreateSeats(int rows, int columns, params (int Row, int Column)[] missing)
    {
        var missingSet = missing.ToHashSet();
        var seats = new List<GridSeat>();
        for (int row = 1; row <= rows; row++)
        {
            for (int column = 1; column <= columns; column++)
            {
                if (missingSet.Contains((row, column))) continue;
                seats.Add(new GridSeat
                {
                    Id = $"R{row}C{column}",
                    Row = row,
                    Column = column
                });
            }
        }
        return seats;
    }

    private static List<Student> CreateStudents(params string[] ids)
        => [.. ids.Select(id => new Student { Id = id, Name = id })];

    private static Dictionary<string, string> Assignments(params (string SeatId, string StudentId)[] pairs)
        => pairs.ToDictionary(p => p.SeatId, p => p.StudentId);

    private static RowShiftStrategy CreateStrategy(
        RowShiftDirection direction = RowShiftDirection.Forward,
        int rowCount = 1,
        int columnCount = 1,
        Random? random = null)
        => new(new RowShiftStrategy.RowShiftConfiguration
        {
            Direction = direction,
            RowCount = rowCount,
            DiagonalColumnCount = columnCount
        }, random: random);

    private static async Task ExecuteWithBaseAsync(
        RowShiftStrategy strategy,
        SeatingWorkspace workspace,
        int rows,
        int columns,
        IEnumerable<string> baseSeatIds,
        IReadOnlyDictionary<string, string> baseAssignments)
    {
        workspace.Context.GridRows = rows;
        workspace.Context.GridColumns = columns;
        workspace.Context.PreviousSeatIds = baseSeatIds.ToList();
        workspace.Context.PreviousAssignments = baseAssignments;
        var result = await strategy.ExecuteAsync(workspace, CancellationToken.None);
        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task Forward_OneRow_CyclesStudentsTowardFrontWithWrap()
    {
        var seats = CreateSeats(GridRows, GridColumns);
        var students = CreateStudents("s1", "s2", "s3", "s4", "s5", "s6");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(
            ("R1C1", "s1"), ("R2C1", "s2"), ("R3C1", "s3"),
            ("R1C2", "s4"), ("R2C2", "s5"), ("R3C2", "s6"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Forward),
            workspace, GridRows, GridColumns, baseSeatIds, assignments);

        // 向前=行号减小；第 1 行绕回最后一行。
        Occupant(seats, "R1C1").Should().Be("s2");
        Occupant(seats, "R2C1").Should().Be("s3");
        Occupant(seats, "R3C1").Should().Be("s1");
        Occupant(seats, "R1C2").Should().Be("s5");
        Occupant(seats, "R2C2").Should().Be("s6");
        Occupant(seats, "R3C2").Should().Be("s4");
    }

    [Fact]
    public async Task Backward_TwoRows_UsesTotalDisplacement()
    {
        var seats = CreateSeats(4, 1);
        var students = CreateStudents("s1", "s2", "s3", "s4");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(
            ("R1C1", "s1"), ("R2C1", "s2"), ("R3C1", "s3"), ("R4C1", "s4"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward, rowCount: 2),
            workspace, 4, 1, baseSeatIds, assignments);

        // 位移 (+2, 0)，在 4 行上分成 1↔3、2↔4 两个循环。
        Occupant(seats, "R1C1").Should().Be("s3");
        Occupant(seats, "R2C1").Should().Be("s4");
        Occupant(seats, "R3C1").Should().Be("s1");
        Occupant(seats, "R4C1").Should().Be("s2");
    }

    [Fact]
    public async Task DiagonalForwardLeft_MovesRowAndColumnWithWrap()
    {
        var seats = CreateSeats(2, 2);
        var students = CreateStudents("s1", "s2", "s3", "s4");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(
            ("R1C1", "s1"), ("R1C2", "s2"), ("R2C1", "s3"), ("R2C2", "s4"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.DiagonalForwardLeft),
            workspace, 2, 2, baseSeatIds, assignments);

        Occupant(seats, "R1C1").Should().Be("s4");
        Occupant(seats, "R1C2").Should().Be("s3");
        Occupant(seats, "R2C1").Should().Be("s2");
        Occupant(seats, "R2C2").Should().Be("s1");
    }

    [Fact]
    public async Task DiagonalBackwardRight_WithTwoRowsAndOneColumn_UsesConfiguredOffsets()
    {
        var seats = CreateSeats(2, 4);
        var students = CreateStudents("s1", "s2", "s3", "s4", "s5", "s6", "s7", "s8");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(
            ("R1C1", "s1"), ("R1C2", "s2"), ("R1C3", "s3"), ("R1C4", "s4"),
            ("R2C1", "s5"), ("R2C2", "s6"), ("R2C3", "s7"), ("R2C4", "s8"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.DiagonalBackwardRight, rowCount: 1, columnCount: 2),
            workspace, 2, 4, baseSeatIds, assignments);

        // 位移 (+1, +2)，在 2×4 上形成四个 2 节点循环。
        Occupant(seats, "R1C1").Should().Be("s7");
        Occupant(seats, "R1C2").Should().Be("s8");
        Occupant(seats, "R1C3").Should().Be("s5");
        Occupant(seats, "R1C4").Should().Be("s6");
        Occupant(seats, "R2C1").Should().Be("s3");
        Occupant(seats, "R2C2").Should().Be("s4");
        Occupant(seats, "R2C3").Should().Be("s1");
        Occupant(seats, "R2C4").Should().Be("s2");
    }

    [Fact]
    public async Task MissingSeat_IsSkippedWhenBuildingCycle()
    {
        var seats = CreateSeats(3, 1, (2, 1));
        var students = CreateStudents("s1", "s3");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R1C1", "s1"), ("R3C1", "s3"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 3, 1, baseSeatIds, assignments);

        // 满轨道行 1→2(缺座跳过)→3→1，剩余座位互换。
        Occupant(seats, "R1C1").Should().Be("s3");
        Occupant(seats, "R3C1").Should().Be("s1");
    }

    [Theory]
    [InlineData(RowShiftDirection.Forward, 1, 1, 2, 3)]
    [InlineData(RowShiftDirection.Backward, 1, 1, 4, 3)]
    [InlineData(RowShiftDirection.DiagonalForwardLeft, 1, 2, 2, 1)]
    [InlineData(RowShiftDirection.DiagonalForwardRight, 1, 2, 2, 5)]
    [InlineData(RowShiftDirection.DiagonalBackwardLeft, 1, 2, 4, 1)]
    [InlineData(RowShiftDirection.DiagonalBackwardRight, 2, 1, 5, 4)]
    public async Task AllDirections_ResolveConfiguredRowAndColumnSigns(
        RowShiftDirection direction,
        int rowCount,
        int columnCount,
        int expectedRow,
        int expectedColumn)
    {
        var seats = CreateSeats(5, 5);
        var workspace = new SeatingWorkspace(CreateStudents("s1"), seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R3C3", "s1"));

        await ExecuteWithBaseAsync(
            CreateStrategy(direction, rowCount, columnCount),
            workspace, 5, 5, baseSeatIds, assignments);

        Occupant(seats, $"R{expectedRow}C{expectedColumn}").Should().Be("s1");
    }

    [Fact]
    public async Task NewSeat_DoesNotParticipateAndStaysEmpty()
    {
        var seats = CreateSeats(2, 2);
        var students = CreateStudents("s1", "s2", "s3");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = new[] { "R1C1", "R1C2", "R2C1" };
        var assignments = Assignments(("R1C1", "s1"), ("R1C2", "s2"), ("R2C1", "s3"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 2, 2, baseSeatIds, assignments);

        // R2C2 是新增座位：不进入循环，保持为空。
        Occupant(seats, "R2C2").Should().BeNull();
        Occupant(seats, "R1C1").Should().Be("s3");
        Occupant(seats, "R2C1").Should().Be("s1");
        // R1C2 所在列只有它一个历史座位，无法形成移动循环，原地不动。
        Occupant(seats, "R1C2").Should().Be("s2");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_NewSeats");
    }

    [Fact]
    public async Task OldEmptySeat_ParticipatesInCycle()
    {
        var seats = CreateSeats(3, 1);
        var students = CreateStudents("s1", "s2");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R1C1", "s1"), ("R2C1", "s2"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 3, 1, baseSeatIds, assignments);

        // R3C1 在上一份结果中已存在但为空，空位也随循环移动：s2 从 R2C1 移到 R3C1，R1C1 变空，s1 从 R1C1 移到 R2C1。
        Occupant(seats, "R1C1").Should().BeNull();
        Occupant(seats, "R2C1").Should().Be("s1");
        Occupant(seats, "R3C1").Should().Be("s2");
    }

    [Fact]
    public async Task FixedSeat_IsNotMovedAndNotDuplicated()
    {
        var seats = CreateSeats(2, 1);
        var students = CreateStudents("s1", "s2");
        var workspace = new SeatingWorkspace(students, seats);
        var fixedSeat = seats.First(s => s.Id == "R2C1");
        workspace.TryAssignSeat(fixedSeat.Id, "s1", out _).Should().BeTrue();
        fixedSeat.IsFixed = true;
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R1C1", "s1"), ("R2C1", "s2"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 2, 1, baseSeatIds, assignments);

        Occupant(seats, "R2C1").Should().Be("s1");
        Occupant(seats, "R1C1").Should().BeNull();
        workspace.BuildSeatingPlan().Assignments.Values.Should().OnlyHaveUniqueItems();
        workspace.BuildSeatingPlan().Assignments.Values.Should().NotContain("s2");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_UnseatedStudents");
    }

    [Fact]
    public async Task UnavailableSeat_IsSkippedAndStudentLossWarns()
    {
        var seats = CreateSeats(2, 1);
        var students = CreateStudents("s1", "s2");
        var workspace = new SeatingWorkspace(students, seats);
        var unavailable = seats.First(s => s.Id == "R1C1");
        unavailable.IsAvailable = false;
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R1C1", "s1"), ("R2C1", "s2"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 2, 1, baseSeatIds, assignments);

        Occupant(seats, "R1C1").Should().BeNull();
        Occupant(seats, "R2C1").Should().Be("s2");
        workspace.BuildSeatingPlan().Assignments.Values.Should().NotContain("s1");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_UnseatedStudents");
    }

    [Fact]
    public async Task MissingBaseSeat_StudentBecomesUnassignedAndWarns()
    {
        var seats = CreateSeats(2, 1, (1, 1));
        var students = CreateStudents("s1", "s2");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = new[] { "R1C1", "R2C1" };
        var assignments = Assignments(("R1C1", "s1"), ("R2C1", "s2"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 2, 1, baseSeatIds, assignments);

        Occupant(seats, "R2C1").Should().Be("s2");
        workspace.BuildSeatingPlan().Assignments.Values.Should().NotContain("s1");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_MissingSeats");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_UnseatedStudents");
    }

    [Fact]
    public async Task StepEqualToGridSize_LogsNoMovementNotNoMovableSeats()
    {
        var seats = CreateSeats(3, 1);
        var students = CreateStudents("s1", "s2", "s3");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R1C1", "s1"), ("R2C1", "s2"), ("R3C1", "s3"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward, rowCount: 3),
            workspace, 3, 1, baseSeatIds, assignments);

        Occupant(seats, "R1C1").Should().Be("s1");
        Occupant(seats, "R2C1").Should().Be("s2");
        Occupant(seats, "R3C1").Should().Be("s3");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_NoMovement");
        workspace.Messages.Should().NotContain(m => m.MessageKey == "RowShift_NoMovableSeats");
    }

    [Fact]
    public async Task RosterChanges_NewStudentNotMovedAndRemovedStudentIgnored()
    {
        var seats = CreateSeats(2, 1);
        var students = CreateStudents("s2", "s3");
        var workspace = new SeatingWorkspace(students, seats);
        var baseSeatIds = seats.Select(s => s.Id).ToList();
        var assignments = Assignments(("R1C1", "s1"), ("R2C1", "s2"));

        await ExecuteWithBaseAsync(
            CreateStrategy(RowShiftDirection.Backward),
            workspace, 2, 1, baseSeatIds, assignments);

        // s1 已被删除 → R1C1 为空；s2 从 R2C1 移到 R1C1；新增的 s3 不参与，仍未分配。
        Occupant(seats, "R1C1").Should().Be("s2");
        Occupant(seats, "R2C1").Should().BeNull();
        workspace.BuildSeatingPlan().Assignments.Values.Should().NotContain("s3");
        workspace.Messages.Should().Contain(m => m.MessageKey == "RowShift_RosterChanged");
    }

    [Fact]
    public async Task WithoutBase_RandomInitialSeatingAndBootstrapMarker()
    {
        var seats = CreateSeats(2, 2);
        var students = CreateStudents("s1", "s2", "s3");
        var workspace = new SeatingWorkspace(students, seats);
        var strategy = CreateStrategy(random: new Random(42));

        var result = await strategy.ExecuteAsync(workspace, CancellationToken.None);

        result.Success.Should().BeTrue();
        workspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue();
        workspace.Messages.Should().Contain(m => m.MessageKey == RowShiftStrategy.BootstrapMessageKey);
        workspace.BuildSeatingPlan().Assignments.Should().HaveCount(3);
        workspace.BuildSeatingPlan().Assignments.Values.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Bootstrap_RespectsFixedSeatsAndLeavesThemUntouched()
    {
        var seats = CreateSeats(2, 1);
        var students = CreateStudents("s1", "s2");
        var workspace = new SeatingWorkspace(students, seats);
        var fixedSeat = seats.First(s => s.Id == "R1C1");
        workspace.TryAssignSeat(fixedSeat.Id, "s1", out _).Should().BeTrue();
        fixedSeat.IsFixed = true;
        var strategy = CreateStrategy(random: new Random(1));

        await strategy.ExecuteAsync(workspace, CancellationToken.None);

        Occupant(seats, "R1C1").Should().Be("s1");
        Occupant(seats, "R2C1").Should().Be("s2");
        workspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue();
    }

    [Fact]
    public async Task NonGridWorkspace_ReturnsFailure()
    {
        var seats = new Seat[]
        {
            new PolarSeat { Id = "p1", Ring = 1, Radius = 1, AngleDegrees = 0 },
            new PolarSeat { Id = "p2", Ring = 2, Radius = 2, AngleDegrees = 0 }
        };
        var workspace = new SeatingWorkspace(CreateStudents("s1", "s2"), seats);
        var strategy = CreateStrategy();

        var result = await strategy.ExecuteAsync(workspace, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Grid");
    }

    [Fact]
    public async Task EmptyWorkspace_DoesNotFailAsNonGrid()
    {
        var workspace = new SeatingWorkspace([], []);
        var result = await CreateStrategy().ExecuteAsync(workspace, CancellationToken.None);

        result.Success.Should().BeTrue();
        RowShiftSupport.IsGridOnlySeats(Array.Empty<Seat>()).Should().BeTrue();
    }

    [Fact]
    public void ValidateConfiguration_RejectsNonPositiveMovement()
    {
        var invalidRow = new RowShiftStrategy(new RowShiftStrategy.RowShiftConfiguration { RowCount = 0 });
        invalidRow.ValidateConfiguration().IsValid.Should().BeFalse();

        var invalidColumn = new RowShiftStrategy(new RowShiftStrategy.RowShiftConfiguration { DiagonalColumnCount = 0 });
        invalidColumn.ValidateConfiguration().IsValid.Should().BeFalse();

        CreateStrategy().ValidateConfiguration().IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task NewWorkspaceWithoutPreviousPlan_DoesNotLeakStrategyState()
    {
        var strategy = CreateStrategy();
        var firstSeats = CreateSeats(2, 1);
        var firstWorkspace = new SeatingWorkspace(CreateStudents("s1", "s2"), firstSeats);
        await ExecuteWithBaseAsync(
            strategy,
            firstWorkspace,
            2,
            1,
            firstSeats.Select(s => s.Id).ToList(),
            Assignments(("R1C1", "s1"), ("R2C1", "s2")));

        var secondSeats = CreateSeats(1, 1);
        var secondWorkspace = new SeatingWorkspace(CreateStudents("s1"), secondSeats);
        var result = await strategy.ExecuteAsync(secondWorkspace, CancellationToken.None);

        result.Success.Should().BeTrue();
        secondWorkspace.WasStrategyBootstrapped(RowShiftStrategy.StrategyId).Should().BeTrue();
    }

    private static string? Occupant(IEnumerable<GridSeat> seats, string seatId)
        => seats.First(s => s.Id == seatId).OccupantId;
}
