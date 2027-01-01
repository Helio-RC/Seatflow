using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using FluentAssertions;
using SeatFlow.Core.DomainServices;
using SeatFlow.Presentation.Avalonia.Controls;

namespace SeatFlow.Presentation.Tests;

/// <summary>分桌尺交互：点击两端、拖动、长按拖动与超过上限的拒绝。</summary>
public class DeskRulerControlTests
{
    private const double SidePadding = 12;

    private static (Window Window, DeskRulerControl Ruler, List<DeskRulerCommit> Commits) Create(
        int columns,
        GridDeskGrouping grouping)
    {
        var commits = new List<DeskRulerCommit>();
        var ruler = new DeskRulerControl
        {
            ColumnCount = columns,
            DeskGrouping = grouping,
            Width = 520,
            Height = 70,
        };
        ruler.CommitCommand = new RelayCommand<DeskRulerCommit>(commit =>
        {
            if (commit is null)
                return;
            commits.Add(commit);
            if (commit.Grouping is not null)
                ruler.DeskGrouping = commit.Grouping;
        });

        var window = new Window { Width = 600, Height = 120, Content = ruler };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, ruler, commits);
    }

    private static Point CellCenter(Window window, DeskRulerControl ruler, int column, int columns)
    {
        double left = SidePadding;
        double right = ruler.Bounds.Width - SidePadding;
        double cellWidth = (right - left) / columns;
        var local = new Point(left + ((column - 0.5) * cellWidth), 20);
        return ruler.TranslatePoint(local, window)!.Value;
    }

    private static void Click(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void 点击未分配列的两端_合并为一桌()
    {
        var grouping = GridDeskGrouping.FromWidths([2, 2, 2, 2], 8).UnassignDeskAtColumn(5);
        var (window, ruler, commits) = Create(8, grouping);

        Click(window, CellCenter(window, ruler, 5, 8));
        commits.Should().BeEmpty("第一次点击只设置起点");

        Click(window, CellCenter(window, ruler, 6, 8));

        commits.Should().ContainSingle();
        commits[0].Error.Should().BeNull();
        commits[0].Grouping!.GroupWidths.Should().Equal(2, 2, 2, 2);
        window.CaptureRenderedFrame().Should().NotBeNull();
        window.Close();
    }

    [AvaloniaFact]
    public void 点击已划分桌组_该桌恢复为未分配列()
    {
        var grouping = GridDeskGrouping.FromWidths([1, 2, 3, 2], 8);
        var (window, ruler, commits) = Create(8, grouping);

        Click(window, CellCenter(window, ruler, 2, 8));

        commits.Should().ContainSingle();
        commits[0].Grouping.Should().NotBeNull();
        commits[0].Grouping!.HasUnassigned.Should().BeTrue();
        commits[0].Grouping!.ColumnDeskNumbers.Should().Equal(1, 0, 0, 2, 2, 2, 3, 3);
        window.Close();
    }

    [AvaloniaFact]
    public void 点击刻度左右留白_不改动分组()
    {
        var grouping = GridDeskGrouping.FromWidths([1, 2, 3, 2], 8);
        var (window, ruler, commits) = Create(8, grouping);
        var rightPadding = ruler.TranslatePoint(
            new Point(ruler.Bounds.Width - 4, 20), window)!.Value;
        var leftPadding = ruler.TranslatePoint(new Point(4, 20), window)!.Value;

        Click(window, rightPadding);
        Click(window, leftPadding);

        commits.Should().BeEmpty();
        ruler.DeskGrouping.Should().BeSameAs(grouping);
        window.Close();
    }

    [AvaloniaFact]
    public void 鼠标拖过未分配列_形成一桌()
    {
        var grouping = GridDeskGrouping.FromWidths([1, 2, 3, 2], 8).UnassignDeskAtColumn(4);
        var (window, ruler, commits) = Create(8, grouping);
        var start = CellCenter(window, ruler, 4, 8);
        var end = CellCenter(window, ruler, 6, 8);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        commits.Should().ContainSingle();
        commits[0].Error.Should().BeNull();
        commits[0].Grouping!.GroupWidths.Should().Equal(1, 2, 3, 2);
        window.Close();
    }

    [AvaloniaFact]
    public void 拖过超过六列_拒绝并报告原因()
    {
        var (window, ruler, commits) = Create(8, GridDeskGrouping.Empty(8));
        var start = CellCenter(window, ruler, 1, 8);
        var end = CellCenter(window, ruler, 7, 8);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        commits.Should().ContainSingle();
        commits[0].Grouping.Should().BeNull();
        commits[0].Error.Should().Be(DeskRulerEditError.TooWide);
        ruler.DeskGrouping!.HasUnassigned.Should().BeTrue("拒绝后不能改变当前分组");
        window.Close();
    }

    [AvaloniaFact]
    public async Task 触屏长按后拖动_划出一桌()
    {
        var (window, ruler, commits) = Create(4, GridDeskGrouping.Empty(4));
        var start = CellCenter(window, ruler, 1, 4);
        var end = CellCenter(window, ruler, 2, 4);

        var touch = window.TouchBegin(start);
        await Task.Delay(520);
        Dispatcher.UIThread.RunJobs();
        window.TouchMove(touch, end);
        window.TouchEnd(touch, end);
        Dispatcher.UIThread.RunJobs();

        commits.Should().ContainSingle("长按后拖动应立即完成一次区间选择");
        commits[0].Error.Should().BeNull();
        commits[0].Grouping!.ColumnDeskNumbers.Should().Equal(1, 1, 0, 0);
        window.Close();
    }

    [AvaloniaFact]
    public void 触屏轻点两端_合并为一桌()
    {
        var grouping = GridDeskGrouping.FromWidths([2, 2, 2, 2], 8).UnassignDeskAtColumn(5);
        var (window, ruler, commits) = Create(8, grouping);
        var first = CellCenter(window, ruler, 5, 8);
        var second = CellCenter(window, ruler, 6, 8);

        var touch = window.TouchBegin(first);
        window.TouchEnd(touch, first);
        Dispatcher.UIThread.RunJobs();
        commits.Should().BeEmpty();

        touch = window.TouchBegin(second);
        window.TouchEnd(touch, second);
        Dispatcher.UIThread.RunJobs();

        commits.Should().ContainSingle();
        commits[0].Error.Should().BeNull();
        commits[0].Grouping!.GroupWidths.Should().Equal(2, 2, 2, 2);
        window.Close();
    }

}
