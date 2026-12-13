using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Telemetry;
using SeatFlow.Presentation.Avalonia.Behaviors;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 设置页卡片网格布局回归测试：卡片被 <c>IsVisible</c> 隐藏后，其余卡片必须重排成整齐的等列网格，
/// 而非在原槽位留下空洞（错位）。
/// 根因：使用 <c>WrapPanel.ItemWidth</c> 时，隐藏子项仍被分配固定宽度、占用列槽位；
/// 修复改为逐卡片设置 <c>Width</c>，隐藏卡片 DesiredSize 归零后不再占位。
/// 网页端只隐藏「更新」卡片——「存储」卡片两端都有（仅其中的数据目录行按平台隐藏）。
/// </summary>
public class SettingsViewLayoutTests
{
    private const double CardSpacing = 16;

    private static (SettingsView View, ShellLayoutService Layout) CreateView()
    {
        var layout = new ShellLayoutService();
        var vm = new SettingsViewModel(
            Substitute.For<IApplicationFacade>(),
            NullDialogService.Instance,
            Substitute.For<IOobeService>(),
            Substitute.For<IFileService>(),
            Substitute.For<ITelemetryService>(),
            Substitute.For<IUpdateService>(),
            Substitute.For<IUrlOpener>(),
            Substitute.For<IServiceProvider>(),
            new KeyboardShortcutHandler(),
            new DialogGate(),
            layout);
        return (new SettingsView { DataContext = vm }, layout);
    }

    /// <summary>模拟网页端：只有「更新」卡片被隐藏（「存储」卡片在网页端仍可见）。</summary>
    private static void HideWebOnlyCards(SettingsView view)
        => view.FindControl<Border>("UpdateCard")!.IsVisible = false;

    /// <summary>按 Bounds.Y 分组断言行内可见卡片数量。</summary>
    private static void AssertRows(WrapPanel panel, params int[] expected)
    {
        var rows = panel.Children
            .Where(c => c.IsVisible)
            .GroupBy(c => Math.Round(c.Bounds.Y, 1))
            .OrderBy(g => g.Key)
            .Select(g => g.Count())
            .ToList();

        rows.Should().Equal(expected);
    }

    private static void AssertVisibleWidths(WrapPanel panel, double expected)
    {
        foreach (var child in panel.Children.Where(c => c.IsVisible))
            child.Bounds.Width.Should().BeApproximately(expected, 1.0);
    }

    /// <summary>
    /// 工具板块（导出/导入数据）按钮高度回归：<c>sf-sm</c> 按钮固定 26px，
    /// 再叠 <c>Padding="12,6"</c> 时内容区只剩 26-12-2=12px，而「图标 + sf-sm 文字」需要 19px，
    /// 文字被压扁裁切。垂直内边距必须为 0（内容由 VerticalContentAlignment=Center 居中）。
    /// </summary>
    [AvaloniaFact]
    public void 工具板块按钮_内容不被压扁()
    {
        var (view, _) = CreateView();
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();

        foreach (var name in new[] { Resources.SeatSets_Export, Resources.SeatSets_Import })
        {
            var button = view.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("sf-sm") && AutomationProperties.GetName(b) == name);

            button.Padding.Top.Should().Be(0, $"{name} 按钮竖向内边距不得挤占 26px 高度");
            button.Padding.Bottom.Should().Be(0, $"{name} 按钮竖向内边距不得挤占 26px 高度");

            var text = button.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("sf-sm"));
            text.Bounds.Height.Should().BeApproximately(
                text.DesiredSize.Height, 0.5, $"{name} 的文案被压扁，说明按钮装不下内容");
        }

        window.Close();
    }

    /// <summary>
    /// 网页端仍要有「存储」卡片：数据目录行按平台隐藏，但删除数据按钮与统计信息两端都提供。
    /// </summary>
    [AvaloniaFact]
    public void 存储卡片_始终可见_删除数据按钮存在()
    {
        var (view, _) = CreateView();
        var window = new Window { Width = 1200, Height = 800, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();

            var storage = view.FindControl<Border>("StorageCard");
            storage.Should().NotBeNull();
            storage!.IsVisible.Should().BeTrue("网页端也保留存储卡片");

            view.GetVisualDescendants().OfType<Button>()
                .Count(b => AutomationProperties.GetName(b) == Resources.Settings_DeleteData)
                .Should().Be(1, "存储卡片里应有「删除数据」按钮");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void 隐藏平台卡片后_可见卡片按两列整齐重排_无空洞()
    {
        var (view, _) = CreateView();
        var window = new Window { Width = 1400, Height = 2000, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();

            var panel = view.FindControl<WrapPanel>("SettingsCards");
            panel.Should().NotBeNull();
            var cards = panel!;
            cards.Children.Count.Should().Be(8, "设置页共 8 张卡片");
            double.IsNaN(cards.ItemWidth).Should().BeTrue("宽度应由逐卡片 Width 控制，而非 WrapPanel.ItemWidth");

            HideWebOnlyCards(view);
            window.UpdateLayout();

            // 7 张可见卡片应在两列布局下排成 2/2/2/1，行内不应有隐藏卡片留下的空洞
            AssertRows(cards, 2, 2, 2, 1);
            AssertVisibleWidths(cards, (cards.Bounds.Width - CardSpacing) / 2);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void 窄屏单列占满宽度_且随布局档位运行时切换重排()
    {
        var (view, layout) = CreateView();
        var window = new Window { Width = 700, Height = 2000, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();

            var panel = view.FindControl<WrapPanel>("SettingsCards");
            panel.Should().NotBeNull();
            var cards = panel!;
            HideWebOnlyCards(view);
            window.UpdateLayout();

            // 初始为桌面档：两列等宽
            AssertRows(cards, 2, 2, 2, 1);
            AssertVisibleWidths(cards, (cards.Bounds.Width - CardSpacing) / 2);

            // 运行时切到紧凑/窄屏档：View 直接响应 CardColumns 变更 → 单列占满可用宽度
            layout.Tier = LayoutTier.Compact;
            window.UpdateLayout();
            AssertRows(cards, 1, 1, 1, 1, 1, 1, 1);
            AssertVisibleWidths(cards, cards.Bounds.Width);

            // 切回桌面档：恢复两列
            layout.Tier = LayoutTier.Desktop;
            window.UpdateLayout();
            AssertRows(cards, 2, 2, 2, 1);
        }
        finally
        {
            window.Close();
        }
    }
}
