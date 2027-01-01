using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;
using AvaloniaApplication = Avalonia.Application;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 策略页禁用态可见性：自身禁用的独立/依赖策略、以及宿主未启用时的依赖策略行应显示灰底和状态提示。
/// </summary>
public class StrategyDisabledAppearanceTests
{
    private static StrategyDisplayInfo Info(
        string id,
        string name,
        int priority,
        bool enabled,
        bool isIndependent = true) => new()
        {
            Id = id,
            DisplayName = name,
            Source = "builtin",
            Priority = priority,
            DefaultPriority = priority,
            IsEnabled = enabled,
            DefaultEnabled = enabled,
            Visible = true,
            IsIndependent = isIndependent,
            Messages = new Dictionary<string, Dictionary<string, string>>()
        };

    private static IApplicationFacade CreateFacade(params StrategyDisplayInfo[] infos)
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.GetStrategiesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(infos.ToList()));
        facade.ListStudentDatasetsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<StudentDatasetInfo>>([]));
        facade.ListVenueSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VenueSummary>>([]));
        return facade;
    }

    private static StrategyConfigurationViewModel CreateVm(IApplicationFacade facade)
        => new(facade, new ShellLayoutService(), NullDialogService.Instance, new DialogGate());

    [AvaloniaFact]
    public async Task 独立策略自身禁用_行标记为停用并提示已禁用()
    {
        var facade = CreateFacade(
            Info("FixedSeat", "固定座位", 100, enabled: true),
            Info("FrontRowRotation", "前排轮换", 50, enabled: false));
        var vm = CreateVm(facade);

        await vm.OnEnterAsync(CancellationToken.None);

        var fixedSeat = vm.Strategies.Single(s => s.Id == "FixedSeat");
        var frontRow = vm.Strategies.Single(s => s.Id == "FrontRowRotation");
        fixedSeat.IsInactive.Should().BeFalse();
        frontRow.IsInactive.Should().BeTrue();
        frontRow.IsBlockedByHost.Should().BeFalse();
        frontRow.InactiveHint.Should().Be(Resources.Common_Disabled);
    }

    [AvaloniaFact]
    public async Task 宿主未启用_依赖策略自身配置保持启用但行标记为停用并提示宿主未启用()
    {
        var facade = CreateFacade(
            Info("RandomFill", "随机填充", 1, enabled: false),
            Info("DeskMate", "同桌", 50, enabled: true, isIndependent: false),
            Info("FixedSeat", "固定座位", 100, enabled: true));
        var vm = CreateVm(facade);
        await vm.OnEnterAsync(CancellationToken.None);

        var randomFill = vm.Strategies.Single(s => s.Id == "RandomFill");
        var deskMate = vm.Strategies.Single(s => s.Id == "DeskMate");
        deskMate.Host.Should().BeSameAs(randomFill);
        deskMate.IsEnabled.Should().BeTrue("宿主禁用只影响生效状态，不应篡改依赖策略自身配置");
        deskMate.IsBlockedByHost.Should().BeTrue();
        deskMate.IsInactive.Should().BeTrue();
        deskMate.InactiveHint.Should().Be(Resources.Strategy_DependentHostDisabled);

        var changed = new List<string>();
        deskMate.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        randomFill.IsEnabled = true;

        deskMate.IsBlockedByHost.Should().BeFalse();
        deskMate.IsInactive.Should().BeFalse();
        changed.Should().Contain(nameof(StrategyItemViewModel.IsInactive));
    }

    [AvaloniaFact]
    public async Task 依赖策略自身禁用_行标记为停用并提示已禁用()
    {
        var facade = CreateFacade(
            Info("RandomFill", "随机填充", 1, enabled: true),
            Info("DeskMate", "同桌", 50, enabled: false, isIndependent: false));
        var vm = CreateVm(facade);
        await vm.OnEnterAsync(CancellationToken.None);

        var deskMate = vm.Strategies.Single(s => s.Id == "DeskMate");
        deskMate.IsBlockedByHost.Should().BeFalse();
        deskMate.IsInactive.Should().BeTrue();
        deskMate.InactiveHint.Should().Be(Resources.Common_Disabled);
    }

    [AvaloniaFact]
    public async Task 禁用行_渲染灰底样式并显示宿主提示()
    {
        var previous = AvaloniaApplication.Current!.RequestedThemeVariant;
        AvaloniaApplication.Current.RequestedThemeVariant = ThemeVariant.Light;
        Window? window = null;
        try
        {
            var facade = CreateFacade(
                Info("RandomFill", "随机填充", 1, enabled: false),
                Info("DeskMate", "同桌", 50, enabled: true, isIndependent: false),
                Info("FixedSeat", "固定座位", 100, enabled: true));
            var vm = CreateVm(facade);
            await vm.OnEnterAsync(CancellationToken.None);

            var view = new StrategyConfigurationView();
            window = new Window { Width = 1000, Height = 700, Content = view };
            window.Show();
            view.DataContext = vm;
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();

            var listBox = view.FindControl<ListBox>("StrategyListBox")!;
            var rows = listBox.GetVisualDescendants()
                .OfType<Border>()
                .Where(b => b.Classes.Contains("sf-strategy-row"))
                .Where(b => b.DataContext is StrategyItemViewModel)
                .ToDictionary(b => ((StrategyItemViewModel)b.DataContext!).Id);
            rows.Should().ContainKeys("RandomFill", "DeskMate", "FixedSeat");
            rows["RandomFill"].Classes.Should().Contain("sf-disabled");
            rows["DeskMate"].Classes.Should().Contain("sf-disabled");
            rows["FixedSeat"].Classes.Should().NotContain("sf-disabled");

            window.TryFindResource("SfDisabledSurfaceColor", ThemeVariant.Light, out var expected)
                .Should().BeTrue();
            var brush = rows["DeskMate"].Background.Should().BeOfType<SolidColorBrush>().Subject;
            brush.Color.Should().Be((Color)expected!);
            rows["DeskMate"].GetVisualDescendants()
                .OfType<TextBlock>()
                .Should().Contain(t => t.IsVisible && t.Text == Resources.Strategy_DependentHostDisabled);
        }
        finally
        {
            window?.Close();
            AvaloniaApplication.Current!.RequestedThemeVariant = previous;
        }
    }
}
