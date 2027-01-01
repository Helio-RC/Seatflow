namespace SeatFlow.Application.Tests.Services;

public class StrategyExecutionPipelineTests
{
    [Fact]
    public async Task ExecuteAsync_StrategiesExecutedInPriorityOrder()
    {
        // Arrange
        var strat1 = Substitute.For<ISeatingStrategy>();
        strat1.Id.Returns("s1");
        strat1.Name.Returns("Strat1");
        strat1.Priority.Returns(5);
        strat1.IsEnabled.Returns(true);
        strat1.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var strat2 = Substitute.For<ISeatingStrategy>();
        strat2.Id.Returns("s2");
        strat2.Name.Returns("Strat2");
        strat2.Priority.Returns(10);
        strat2.IsEnabled.Returns(true);
        strat2.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var pipeline = new StrategyExecutionPipeline([strat1, strat2]);
        var workspace = new SeatingWorkspace(new List<Student>(), new List<Seat>());

        // Act
        await pipeline.ExecuteAsync(workspace, cancellationToken: CancellationToken.None);

        // Assert: strat2 (priority 10) called before strat1 (priority 5)
        Received.InOrder(() =>
        {
            strat2.ExecuteAsync(workspace, Arg.Any<CancellationToken>());
            strat1.ExecuteAsync(workspace, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task ExecuteAsync_FixedSeatAlwaysRunsFirstAndMarksExecuted()
    {
        var fixedSeat = Substitute.For<ISeatingStrategy>();
        fixedSeat.Id.Returns(FixedSeatStrategy.StrategyId);
        fixedSeat.Name.Returns("FixedSeat");
        fixedSeat.Priority.Returns(1); // 即使被调低，也必须先执行
        fixedSeat.IsEnabled.Returns(true);
        fixedSeat.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var highPriority = Substitute.For<ISeatingStrategy>();
        highPriority.Id.Returns("HighPriority");
        highPriority.Name.Returns("HighPriority");
        highPriority.Priority.Returns(100);
        highPriority.IsEnabled.Returns(true);
        highPriority.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var pipeline = new StrategyExecutionPipeline([highPriority, fixedSeat]);
        var workspace = new SeatingWorkspace(new List<Student>(), new List<Seat>());

        await pipeline.ExecuteAsync(workspace, cancellationToken: CancellationToken.None);

        Received.InOrder(() =>
        {
            fixedSeat.ExecuteAsync(workspace, Arg.Any<CancellationToken>());
            highPriority.ExecuteAsync(workspace, Arg.Any<CancellationToken>());
        });
        workspace.WasStrategyExecuted(FixedSeatStrategy.StrategyId).Should().BeTrue();
        workspace.WasStrategyExecuted("HighPriority").Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_DisabledStrategyNotCalled()
    {
        var strat = Substitute.For<ISeatingStrategy>();
        strat.IsEnabled.Returns(false);
        var pipeline = new StrategyExecutionPipeline([strat]);
        var workspace = new SeatingWorkspace(new List<Student>(), new List<Seat>());

        await pipeline.ExecuteAsync(workspace, cancellationToken: CancellationToken.None);

        await strat.DidNotReceive().ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_ProgressReported()
    {
        var strat1 = Substitute.For<ISeatingStrategy>();
        strat1.Priority.Returns(1);
        strat1.IsEnabled.Returns(true);
        strat1.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var strat2 = Substitute.For<ISeatingStrategy>();
        strat2.Priority.Returns(2);
        strat2.IsEnabled.Returns(true);
        strat2.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var pipeline = new StrategyExecutionPipeline([strat1, strat2]);
        var workspace = new SeatingWorkspace(new List<Student>(), new List<Seat>());
        var progress = Substitute.For<IProgress<SeatingProgress>>();

        await pipeline.ExecuteAsync(workspace, progress, CancellationToken.None);

        // 报告两次进度（每个策略一次）
        progress.Received(2).Report(Arg.Any<SeatingProgress>());
    }

    [Fact]
    public async Task ExecuteAsync_FailureLoggedButNotThrown()
    {
        var strat = Substitute.For<ISeatingStrategy>();
        strat.Priority.Returns(1);
        strat.IsEnabled.Returns(true);
        strat.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = false, Message = "Error" }));

        var pipeline = new StrategyExecutionPipeline([strat]);
        var workspace = new SeatingWorkspace(new List<Student>(), new List<Seat>());

        // 默认不抛出异常
        var plan = await pipeline.ExecuteAsync(workspace, cancellationToken: CancellationToken.None);
        plan.Should().NotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_CancellationThrows()
    {
        var strat = Substitute.For<ISeatingStrategy>();
        strat.Priority.Returns(1);
        strat.IsEnabled.Returns(true);
        strat.ExecuteAsync(Arg.Any<SeatingWorkspace>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new StrategyExecutionResult { Success = true }));

        var pipeline = new StrategyExecutionPipeline([strat]);
        var workspace = new SeatingWorkspace(new List<Student>(), new List<Seat>());
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await pipeline.Awaiting(p => p.ExecuteAsync(workspace, cancellationToken: cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }
}
