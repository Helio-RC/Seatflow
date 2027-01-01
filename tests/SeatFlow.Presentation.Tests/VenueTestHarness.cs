using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Tests;

/// <summary>会场页相关测试共用的会场加载夹具与画布坐标换算。</summary>
internal static class VenueTestHarness
{
    internal sealed class LoadedVenue
    {
        public required VenueConfigurationViewModel Vm { get; init; }
        public required IApplicationFacade Facade { get; init; }
        public required List<ClassroomLayoutDefinition> Saved { get; init; }
    }

    internal static ClassroomLayoutDefinition GridLayout(
        Obstacle[]? doors = null,
        int rows = 3,
        int columns = 3,
        double horizontal = 60,
        double vertical = 45,
        double intra = 40,
        double inter = 32,
        List<int>? columnRowCounts = null,
        string id = "v1",
        string name = "测试会场",
        List<int>? deskGroupWidths = null)
        => new()
        {
            Id = id,
            Name = name,
            LayoutType = LayoutType.Grid,
            Metadata = new GridLayoutMetadata
            {
                Rows = rows,
                Columns = columns,
                HorizontalSpacing = horizontal,
                VerticalSpacing = vertical,
                OriginX = 200,
                OriginY = 200,
                SeatsPerDesk = 2,
                DeskGroupWidths = deskGroupWidths ?? [],
                IntraDeskSpacing = intra,
                InterDeskSpacing = inter,
                ColumnRowCounts = columnRowCounts ?? [],
            },
            Obstacles = doors is null ? [] : [.. doors],
        };

    internal static ClassroomLayoutDefinition FreeformLayout() => new()
    {
        Id = "v1",
        Name = "自由点",
        LayoutType = LayoutType.Freeform,
    };

    internal static Obstacle Door(string id, double x = 10, double y = 20, string? label = null)
        => new()
        {
            Id = id,
            X = x,
            Y = y,
            Width = 36,
            Height = 24,
            Type = "Door",
            Label = label,
        };

    internal static string DoorName(int number) => string.Format(Resources.Venue_DoorFmt, number);

    internal static async Task<LoadedVenue> CreateLoadedAsync(ClassroomLayoutDefinition layout)
    {
        var saved = new List<ClassroomLayoutDefinition>();
        var facade = Substitute.For<IApplicationFacade>();
        facade.LoadVenueAsync(layout.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(layout));
        facade.ListVenueSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VenueSummary>>([new VenueSummary(layout.Id, layout.Name)]));
        facade.SaveVenueAsync(
                Arg.Any<string>(),
                Arg.Do<ClassroomLayoutDefinition>(saved.Add),
                Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var vm = new VenueConfigurationViewModel(
            facade,
            Substitute.For<IFileService>(),
            Substitute.For<IDialogGate>(),
            new ShellLayoutService(),
            NullDialogService.Instance);

        vm.SelectedVenueItem = new VenueItem(layout.Id, layout.Name);
        await WaitUntilAsync(() => vm.LayoutName == layout.Name && vm.PreviewSnapshot is not null);
        return new LoadedVenue { Vm = vm, Facade = facade, Saved = saved };
    }

    internal static async Task<VenueConfigurationViewModel> CreateLoadedVmAsync(ClassroomLayoutDefinition layout)
        => (await CreateLoadedAsync(layout)).Vm;

    internal static VenueConfigurationViewModel CreateUnloadedVm()
        => new(
            Substitute.For<IApplicationFacade>(),
            Substitute.For<IFileService>(),
            Substitute.For<IDialogGate>(),
            new ShellLayoutService(),
            NullDialogService.Instance);

    internal static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var started = Environment.TickCount64;
        while (!condition() && Environment.TickCount64 - started < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }

        if (!condition())
            throw new TimeoutException($"等待条件超时（{timeoutMs}ms）");
    }

    /// <summary>当前板面右侧之外的一处板面坐标；位于座位区蒙版之外，供门放置测试点击。</summary>
    internal static Point PerimeterClick(VenueConfigurationViewModel vm)
    {
        var snapshot = vm.PreviewSnapshot!;
        return new Point(snapshot.BoardWidth + 8, snapshot.BoardHeight / 2);
    }

    /// <summary>按画布当前的居中/平移/缩放规则反算板面坐标对应的画布坐标。</summary>
    internal static Point ToCanvasPoint(SeatingCanvas canvas, Point board)
    {
        var zoom = canvas.Zoom;
        var snapshot = canvas.Snapshot!;
        var contentWidth = snapshot.BoardWidth * zoom;
        var contentHeight = snapshot.BoardHeight * zoom;
        var offsetX = contentWidth + (SeatingCanvas.BoardMargin * 2) < canvas.Bounds.Width
            ? (canvas.Bounds.Width - contentWidth) / 2
            : SeatingCanvas.BoardMargin;
        var offsetY = contentHeight + (SeatingCanvas.BoardMargin * 2) < canvas.Bounds.Height
            ? (canvas.Bounds.Height - contentHeight) / 2
            : SeatingCanvas.BoardMargin;
        var pan = canvas.PanOffset;
        return new Point(
            offsetX + pan.X + (board.X * zoom),
            offsetY + pan.Y + (board.Y * zoom));
    }

    internal static Point ToWindowPoint(SeatingCanvas canvas, Window window, Point board)
        => canvas.TranslatePoint(ToCanvasPoint(canvas, board), window)!.Value;
}
