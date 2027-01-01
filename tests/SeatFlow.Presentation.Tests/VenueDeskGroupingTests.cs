using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using SeatFlow.Core.DomainServices;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>会场页「同桌分组」：旧数据回退、列数适配、保存补全与隐藏间距。</summary>
public class VenueDeskGroupingTests
{
    [AvaloniaFact]
    public async Task 载入旧会场_按每桌人数还原分组()
    {
        var vm = await CreateLoadedVmAsync(GridLayout(columns: 7));

        vm.GridDeskGroups.GroupWidths.Should().Equal(2, 2, 2, 1);
    }

    [AvaloniaFact]
    public async Task 载入新会场_按实际桌宽还原分组()
    {
        var vm = await CreateLoadedVmAsync(
            GridLayout(columns: 8, deskGroupWidths: [1, 2, 3, 2]));

        vm.GridDeskGroups.GroupWidths.Should().Equal(1, 2, 3, 2);
        vm.PreviewSeatCount.Should().Be(3 * 8, "所有列都已分桌时预览包含全部座位");
    }

    [AvaloniaFact]
    public async Task 修改列数_自动适配桌组()
    {
        var vm = await CreateLoadedVmAsync(
            GridLayout(columns: 8, deskGroupWidths: [1, 2, 3, 2]));

        vm.GridColumns = 10;

        vm.GridDeskGroups.GroupWidths.Should().Equal(1, 2, 3, 4);
    }

    [AvaloniaFact]
    public async Task 保存会场_未分配列自动成桌并回写页面()
    {
        var h = await CreateLoadedAsync(GridLayout(columns: 8));
        h.Vm.GridDeskGroups = GridDeskGrouping.Empty(8);

        await h.Vm.SaveVenueCommand.ExecuteAsync(null);

        var meta = h.Saved.Should().ContainSingle().Subject.Metadata
            .Should().BeOfType<GridLayoutMetadata>().Subject;
        meta.DeskGroupWidths.Should().Equal(2, 2, 2, 2);
        meta.SeatsPerDesk.Should().Be(2);
        h.Vm.GridDeskGroups.GroupWidths.Should().Equal(2, 2, 2, 2);
        h.Vm.HasGridDeskGroupingError.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 保存会场_隐藏间距的已保存值仍写回()
    {
        var h = await CreateLoadedAsync(GridLayout(columns: 4, intra: 33, inter: 44));

        await h.Vm.SaveVenueCommand.ExecuteAsync(null);

        var meta = h.Saved.Should().ContainSingle().Subject.Metadata
            .Should().BeOfType<GridLayoutMetadata>().Subject;
        meta.IntraDeskSpacing.Should().Be(33);
        meta.InterDeskSpacing.Should().Be(44);
    }

    [AvaloniaFact]
    public async Task 分桌尺提交_错误显示提示_成功清除()
    {
        var vm = await CreateLoadedVmAsync(GridLayout(columns: 8));

        vm.CommitDeskGroupingCommand.Execute(new DeskRulerCommit(null, DeskRulerEditError.TooWide));

        vm.GridDeskGroupingError.Should().Be(Resources.Venue_DeskGroupingTooWide);
        vm.HasGridDeskGroupingError.Should().BeTrue();

        var grouping = GridDeskGrouping.FromWidths([1, 2, 3, 2], 8);
        vm.CommitDeskGroupingCommand.Execute(new DeskRulerCommit(grouping, null));

        vm.GridDeskGroups.GroupWidths.Should().Equal(1, 2, 3, 2);
        vm.GridDeskGroupingError.Should().BeNull();
        vm.HasGridDeskGroupingError.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task 视图_隐藏两项间距并显示分桌尺()
    {
        var vm = await CreateLoadedVmAsync(GridLayout(columns: 8));
        var view = new VenueConfigurationView { DataContext = vm };
        var window = new Window { Width = 1300, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();

        var ruler = view.GetVisualDescendants().OfType<DeskRulerControl>().Should().ContainSingle().Subject;
        double minimumWidth = (2 * ruler.SidePadding)
            + (vm.GridColumns * DeskRulerControl.MinCellWidth);
        ruler.Bounds.Width.Should().BeGreaterThan(minimumWidth, "分桌尺应铺满卡片可用宽度，而不是停在最小宽度");
        var textBlocks = view.GetVisualDescendants().OfType<TextBlock>().ToList();
        textBlocks.Any(t => t.Text == "桌内间距").Should().BeFalse();
        textBlocks.Any(t => t.Text == "桌间距").Should().BeFalse();
        textBlocks.Any(t => t.Text == "每桌人数").Should().BeFalse();
        textBlocks.Any(t => t.Text == Resources.Venue_DeskGrouping).Should().BeTrue();
        window.Close();
    }
}
