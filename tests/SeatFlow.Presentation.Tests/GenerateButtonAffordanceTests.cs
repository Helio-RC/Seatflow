using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAssertions;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Controls;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.Tokens;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;
using AvaloniaApplication = Avalonia.Application;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 生成按钮的长按可发现性（用户反馈：长按连续生成被忽视）：
/// 悬停把文案换成「长按连续生成」（禁用时不换）、按下 400ms 渐进加深到 <c>SfAccentStrongBrush</c>、
/// 松开 120ms 回弹、长按成立后收回悬停文案（<c>.sf-holding</c>）。
/// 样式契约见 <c>Components.axaml</c> 的 <c>sf-hold</c> 块；像素用例锚定的是令牌色本身，
/// 改令牌或改过渡时长都会在这里暴露。
/// </summary>
public class GenerateButtonAffordanceTests
{
    private const string NormalLabelClass = "sf-hold-label";
    private const string HoverLabelClass = "sf-hold-label-hover";

    /// <summary>与生产按钮同构：图标 + 叠在一起的常态/悬停两段文案。</summary>
    private static HoldRepeatButton CreateGenerateButton(bool withHoldAffordance = true)
    {
        var button = new HoldRepeatButton
        {
            Width = 160,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FluentIcon { Icon = Icon.ArrowSync, FontSize = 14 },
                    new Grid
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Classes = { "sf-sm", NormalLabelClass }, Text = "生成座位安排" },
                            new TextBlock { Classes = { "sf-sm", HoverLabelClass }, Text = "长按连续生成" },
                        },
                    },
                },
            },
        };

        button.Classes.Add("sf-btn");
        button.Classes.Add("sf-primary");
        if (withHoldAffordance) button.Classes.Add("sf-hold");
        return button;
    }

    private static (HoldRepeatButton Button, Window Window) CreateButtonWindow(bool withHoldAffordance = true)
    {
        var button = CreateGenerateButton(withHoldAffordance);
        var window = new Window { Width = 400, Height = 120, Content = button };
        window.Show();
        window.UpdateLayout();
        return (button, window);
    }

    private static Point Center(Window window, Control control)
        => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static TextBlock Label(Control button, string className)
        => button.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(t => t.Classes.Contains(className));

    /// <summary>
    /// 从主题字典里取令牌 <c>Color</c>（如 <c>SfAccentHoverColor</c>）换算成亮度（0–255 加权和）。
    /// 取 Color 而不是 Brush：外层 Brush 的 Color 是 DynamicResource，读到的始终是应用级主题解析值，
    /// 窗口级 RequestedThemeVariant 不生效。
    /// </summary>
    private static double TokenLuminance(Window window, string colorKey, ThemeVariant variant)
    {
        window.TryFindResource(colorKey, variant, out var value).Should().BeTrue($"{colorKey} 应存在于主题字典");
        var color = (Color)value!;
        return (0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B);
    }

    /// <summary>采样按钮左侧空白处的背景像素亮度；取 3 个横向采样点求均值，避开单个抗锯齿像素。</summary>
    private static double SampleBackgroundLuminance(Window window, Control button)
    {
        var frame = window.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        using var fb = frame!.Lock();

        var samples = new List<double>();
        foreach (var offsetX in new[] { 4.0, 6.0, 8.0 })
        {
            var point = button.TranslatePoint(new Point(offsetX, button.Bounds.Height / 2), window)!.Value;
            var offset = ((int)point.Y * fb.RowBytes) + ((int)point.X * 4);
            var b0 = Marshal.ReadByte(fb.Address, offset);
            var b1 = Marshal.ReadByte(fb.Address, offset + 1);
            var b2 = Marshal.ReadByte(fb.Address, offset + 2);
            var (r, g, b) = fb.Format == PixelFormat.Bgra8888 ? (b2, b1, b0) : (b0, b1, b2);
            samples.Add((0.299 * r) + (0.587 * g) + (0.114 * b));
        }

        return samples.Average();
    }

    /// <summary>渐深时长与长按阈值同源（CHANGELOG 的承诺）：两者都必须是 400ms。</summary>
    [AvaloniaFact]
    public void 长按阈值与渐深时长同源()
    {
        var holdDelay = (int)HoldRepeatButton.HoldDelayProperty.GetDefaultValue(typeof(HoldRepeatButton));

        holdDelay.Should().Be(400, "长按判定阈值是 400ms");
        holdDelay.Should().Be((int)MotionTokens.Hold.TotalMilliseconds, "颜色到最深与长按成立必须同一刻");
    }

    [AvaloniaFact]
    public void 悬停_换成悬停文案_禁用时不换()
    {
        var (button, window) = CreateButtonWindow();
        var normal = Label(button, NormalLabelClass);
        var hover = Label(button, HoverLabelClass);

        normal.IsVisible.Should().BeTrue("未悬停时显示常态文案");
        hover.IsVisible.Should().BeFalse("未悬停时不显示长按提示");

        window.MouseMove(Center(window, button), RawInputModifiers.None);
        window.UpdateLayout();

        normal.IsVisible.Should().BeFalse("悬停后常态文案让位给长按提示");
        hover.IsVisible.Should().BeTrue("悬停后显示「长按连续生成」");

        // 禁用时不换字：否则等于暗示一个按不动的操作
        button.IsEnabled = false;
        window.UpdateLayout();

        normal.IsVisible.Should().BeTrue("禁用时恢复常态文案");
        hover.IsVisible.Should().BeFalse("禁用时不得显示长按提示");

        window.Close();
    }

    [AvaloniaFact]
    public void 长按成立_收回悬停文案_松开恢复()
    {
        var (button, window) = CreateButtonWindow();
        var normal = Label(button, NormalLabelClass);
        var hover = Label(button, HoverLabelClass);

        window.MouseMove(Center(window, button), RawInputModifiers.None);
        window.UpdateLayout();
        hover.IsVisible.Should().BeTrue("前置：悬停已换成提示文案");

        // code-behind 在 HoldStarted / HoldEnded 里切的就是这个类
        button.Classes.Add("sf-holding");
        window.UpdateLayout();

        normal.IsVisible.Should().BeTrue("长按进行中回到常态文案（已经在连续生成）");
        hover.IsVisible.Should().BeFalse("长按进行中不再提示「长按我」");

        button.Classes.Remove("sf-holding");
        window.UpdateLayout();

        hover.IsVisible.Should().BeTrue("松开后恢复悬停提示");

        window.Close();
    }

    [AvaloniaFact]
    public async Task 按下_浅色主题_渐进变深并封顶()
    {
        // 主题切在 Application 上（与 AccentButtonForegroundTests 一致）：headless 下窗口级
        // RequestedThemeVariant 不会让 App 级 DynamicResource 重新取色，实测仍按浅色渲染
        AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
        try
        {
            var (button, window) = CreateButtonWindow();

            var hoverToken = TokenLuminance(window, "SfAccentHoverColor", ThemeVariant.Light);
            var strongToken = TokenLuminance(window, "SfAccentStrongColor", ThemeVariant.Light);
            strongToken.Should().BeLessThan(hoverToken, "浅色下 SfAccentStrong 比 SfAccentHover 深一档");

            var point = Center(window, button);
            window.MouseMove(point, RawInputModifiers.None);
            window.UpdateLayout();
            await Task.Delay(200); // 悬停色本身也走 Quick 过渡，等它落定再做基准

            var hover = SampleBackgroundLuminance(window, button);
            hover.Should().BeApproximately(hoverToken, 2, "悬停态应落在 SfAccentHoverBrush；偏差说明悬停被拖成了两级过渡");

            window.MouseDown(point, MouseButton.Left);
            await Task.Delay(120);
            var early = SampleBackgroundLuminance(window, button);

            await Task.Delay(600);
            var settled = SampleBackgroundLuminance(window, button);

            settled.Should().BeApproximately(strongToken, 2, "按住后封顶于 SfAccentStrongBrush");
            early.Should().BeLessThan(hover, "按下后 120ms 应已经开始变深（渐进而非瞬切）");
            early.Should().BeGreaterThan(settled, "120ms 时还未到达最深（400ms 才封顶）");

            window.MouseUp(point, MouseButton.Left);
            await Task.Delay(200); // 回弹用 Quick(120ms)：若回弹也是 400ms，这里仍在半途
            SampleBackgroundLuminance(window, button)
                .Should().BeApproximately(hoverToken, 2, "松开后应在 Quick 内回到悬停色");

            window.Close();
        }
        finally
        {
            AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }

    [AvaloniaFact]
    public async Task 按下_暗色主题_渐进变亮并封顶()
    {
        AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        try
        {
            var (button, window) = CreateButtonWindow();

            var hoverToken = TokenLuminance(window, "SfAccentHoverColor", ThemeVariant.Dark);
            var strongToken = TokenLuminance(window, "SfAccentStrongColor", ThemeVariant.Dark);
            strongToken.Should().BeGreaterThan(hoverToken, "暗色下「加深」跟随令牌变亮");

            var point = Center(window, button);
            window.MouseMove(point, RawInputModifiers.None);
            window.UpdateLayout();
            await Task.Delay(200);

            var hover = SampleBackgroundLuminance(window, button);
            hover.Should().BeApproximately(hoverToken, 2, "悬停态应落在 SfAccentHoverBrush");

            window.MouseDown(point, MouseButton.Left);
            await Task.Delay(120);
            var early = SampleBackgroundLuminance(window, button);

            await Task.Delay(600);
            var settled = SampleBackgroundLuminance(window, button);

            settled.Should().BeApproximately(strongToken, 2, "按住后封顶于 SfAccentStrongBrush");
            early.Should().BeGreaterThan(hover, "暗色下按下后 120ms 已开始变亮（渐进而非瞬切）");
            early.Should().BeLessThan(settled, "120ms 时还未到达最亮（400ms 才封顶）");

            window.MouseUp(point, MouseButton.Left);
            await Task.Delay(200);
            SampleBackgroundLuminance(window, button)
                .Should().BeApproximately(hoverToken, 2, "松开后应在 Quick 内回到悬停色");

            window.Close();
        }
        finally
        {
            AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }

    /// <summary>
    /// 作用域对照：不带 <c>sf-hold</c> 的普通主按钮保持原有按下反馈（Quick，120ms 内即到 <c>SfAccentStrongBrush</c>），
    /// 不会被这次的「400ms 渐深」波及。
    /// </summary>
    [AvaloniaFact]
    public async Task 普通主按钮_按下反馈不变_不走四百毫秒渐深()
    {
        AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
        try
        {
            var (button, window) = CreateButtonWindow(withHoldAffordance: false);
            var strongToken = TokenLuminance(window, "SfAccentStrongColor", ThemeVariant.Light);

            var point = Center(window, button);
            window.MouseMove(point, RawInputModifiers.None);
            window.UpdateLayout();
            await Task.Delay(200);

            window.MouseDown(point, MouseButton.Left);
            await Task.Delay(140);

            SampleBackgroundLuminance(window, button)
                .Should().BeApproximately(strongToken, 2, "没有 sf-hold 的按钮应在 Quick 内直接到按下色，不做 400ms 渐深");

            window.MouseUp(point, MouseButton.Left);
            window.Close();
        }
        finally
        {
            AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }

    /// <summary>
    /// 真实视图接线：两颗生成按钮都带 <c>sf-hold</c> + 两段文案 + 无障碍说明，且在真实 XAML 上悬停确实换字，
    /// 防止以后有人把内容改回单段文案或把类名摘掉。
    /// </summary>
    [AvaloniaFact]
    public void 工作台两颗生成按钮_均接入长按提示()
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.ListVenueSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VenueSummary>>([]));
        facade.ListStudentDatasetsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([]));
        facade.GetStrategiesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new List<StrategyDisplayInfo>()));
        facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppSettings()));

        var vm = new SeatingArrangementViewModel(
            facade,
            Substitute.For<IFileService>(),
            Substitute.For<IArrangementCounterService>(),
            new ShellLayoutService(),
            new WelcomeCardViewModel(NullDialogService.Instance),
            Substitute.For<IServiceProvider>(),
            NullDialogService.Instance);

        var view = new SeatingArrangementView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();
        window.UpdateLayout();

        foreach (var name in new[] { "GenerateButton", "WelcomeGenerateButton" })
        {
            var button = view.FindControl<HoldRepeatButton>(name);
            button.Should().NotBeNull($"{name} 应仍是长按控件");
            button!.Classes.Should().Contain("sf-hold", $"{name} 需要接入 sf-hold 外观");

            var labels = Labels(button);
            labels.Should().HaveCount(2, $"{name} 需要两段文案（常态 + 悬停）");
            labels.Single(t => t.Classes.Contains(NormalLabelClass)).Text
                .Should().Be(Resources.Seating_Generate);
            labels.Single(t => t.Classes.Contains(HoverLabelClass)).Text
                .Should().Be(Resources.Seating_GenerateHoldHover);

            AutomationProperties.GetHelpText(button).Should()
                .Be(Resources.Seating_GenerateHoldTip, "键盘/读屏用户靠 HelpText 拿到长按说明");
        }

        // 真实 XAML 上的换字（禁用态由绑定驱动，这里直接放开以免依赖 VM 选择状态）
        var toolbarButton = view.FindControl<HoldRepeatButton>("GenerateButton")!;
        var normal = Label(toolbarButton, NormalLabelClass);
        var hover = Label(toolbarButton, HoverLabelClass);
        toolbarButton.IsEnabled = true;
        window.UpdateLayout();

        window.MouseMove(Center(window, toolbarButton), RawInputModifiers.None);
        window.UpdateLayout();

        normal.IsVisible.Should().BeFalse("真实工作台按钮悬停后应隐藏常态文案");
        hover.IsVisible.Should().BeTrue("真实工作台按钮悬停后应显示「长按连续生成」");

        window.Close();
    }

    /// <summary>按内容结构取「图标 + Grid{两段文案}」里的两段文案（不依赖视觉树，图标模板里也有 Grid）。</summary>
    private static List<TextBlock> Labels(ContentControl button)
        => (button.Content as StackPanel)?.Children
               .OfType<Grid>()
               .SelectMany(grid => grid.Children.OfType<TextBlock>())
               .ToList()
           ?? [];
}
