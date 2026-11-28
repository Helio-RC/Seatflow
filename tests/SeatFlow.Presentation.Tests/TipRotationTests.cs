using Avalonia.Headless.XUnit;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Presentation.Avalonia.Helpers;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 工作台空态提示轮换状态机：随机起点、顺序循环、单条不启表、指针停留暂停、
/// 生成后停表、离开页面停表、数据缺失回退到 resx 原文案。
/// </summary>
public class TipRotationTests
{
    private static SeatingArrangementViewModel CreateVm() => new(
        Substitute.For<IApplicationFacade>(),
        Substitute.For<IFileService>(),
        Substitute.For<IArrangementCounterService>(),
        new ShellLayoutService(),
        new WelcomeCardViewModel(NullDialogService.Instance),
        Substitute.For<IServiceProvider>(),
        NullDialogService.Instance);

    private static TipItem[] TipItems(int count) =>
        Enumerable.Range(0, count).Select(i => new TipItem($"t{i}", $"提示 {i}", null)).ToArray();

    [AvaloniaFact]
    public void Start_WithRealTips_PicksIndexInRangeAndStartsTimer()
    {
        var vm = CreateVm();

        vm.StartTipRotation();

        vm.TipCount.Should().BeGreaterThan(1);
        vm.CurrentTipIndex.Should().BeInRange(0, vm.TipCount - 1);
        vm.IsTipTimerRunning.Should().BeTrue();
        vm.CurrentTipText.Should().NotBeNullOrWhiteSpace();
        vm.TipOpacity.Should().Be(1d);
    }

    [AvaloniaFact]
    public void Start_WithSingleTip_ShowsItWithoutTimer()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => [new TipItem("only", "唯一一条", null)];

        vm.StartTipRotation();

        vm.CurrentTipText.Should().Be("唯一一条");
        vm.CurrentTipIndex.Should().Be(0);
        vm.IsTipTimerRunning.Should().BeFalse("单条提示不需要定时器");
    }

    [AvaloniaFact]
    public void Start_WithNoTips_FallsBackToResourceTextWithoutTimer()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => [];

        vm.StartTipRotation();

        vm.CurrentTipText.Should().Be(Resources.Seating_GenerateHoldInlineTip);
        vm.CurrentTipHasIcon.Should().BeFalse();
        vm.IsTipTimerRunning.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Start_AppliesIconFromTip()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () =>
        [
            new TipItem("with-icon", "带图标", FluentIcons.Common.Icon.ArrowSync),
            new TipItem("no-icon", "无图标", null),
        ];

        vm.StartTipRotation();

        // 起手是随机的，两条都走一遍确认图标映射
        var seen = new List<(bool HasIcon, string Text)>();
        for (var i = 0; i < 2; i++)
        {
            seen.Add((vm.CurrentTipHasIcon, vm.CurrentTipText));
            vm.AdvanceTipStep();
        }

        seen.Should().ContainSingle(s => s.HasIcon && s.Text == "带图标");
        seen.Should().ContainSingle(s => !s.HasIcon && s.Text == "无图标");
    }

    [AvaloniaFact]
    public void AdvanceTipStep_CyclesInOrderAndWrapsAround()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(3);
        vm.StartTipRotation();

        var start = vm.CurrentTipIndex;
        var sequence = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            vm.AdvanceTipStep();
            sequence.Add(vm.CurrentTipIndex);
        }

        sequence.Should().Equal(
            new[] { (start + 1) % 3, (start + 2) % 3, start },
            "顺序循环并回到起点");
    }

    [AvaloniaFact]
    public void AdvanceTipStep_WithSingleTip_KeepsIndex()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(1);
        vm.StartTipRotation();

        vm.AdvanceTipStep();

        vm.CurrentTipIndex.Should().Be(0);
        vm.CurrentTipText.Should().Be("提示 0");
    }

    [AvaloniaFact]
    public void Pause_StopsTimer_AndResume_RestartsIt()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        vm.IsTipTimerRunning.Should().BeTrue();

        vm.PauseTipRotation();
        vm.IsTipPaused.Should().BeTrue();
        vm.IsTipTimerRunning.Should().BeFalse();

        vm.ResumeTipRotation();
        vm.IsTipPaused.Should().BeFalse();
        vm.IsTipTimerRunning.Should().BeTrue();

        vm.StopTipRotation();
    }

    [AvaloniaFact]
    public void Resume_WithoutPause_DoesNotStartTimer()
    {
        var vm = CreateVm();

        // 从未进入页面：Resume 不应凭空启表
        vm.ResumeTipRotation();

        vm.IsTipTimerRunning.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task AnimatedAdvance_FadesOutThenRestoresOpacityAndAdvances()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        var start = vm.CurrentTipIndex;

        var rotation = vm.AdvanceTipAnimatedAsync();

        vm.TipOpacity.Should().Be(0d, "先淡出再换文案");

        await rotation;

        vm.TipOpacity.Should().Be(1d, "换完文案要恢复不透明度，否则提示会滞留为透明");
        vm.CurrentTipIndex.Should().Be((start + 1) % 2);
    }

    [AvaloniaFact]
    public async Task AnimatedAdvance_WhilePaused_DoesNothing()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        var start = vm.CurrentTipIndex;
        vm.PauseTipRotation();

        await vm.AdvanceTipAnimatedAsync();

        vm.CurrentTipIndex.Should().Be(start, "指针停留期间不应换内容");
        vm.TipOpacity.Should().Be(1d);
    }

    [AvaloniaFact]
    public async Task PauseDuringFade_RestoresOpacity()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        var start = vm.CurrentTipIndex;

        var rotation = vm.AdvanceTipAnimatedAsync();
        vm.TipOpacity.Should().Be(0d);
        vm.PauseTipRotation();
        await rotation;

        vm.TipOpacity.Should().Be(1d, "暂停打断淡出不能让提示滞留为透明");
        vm.CurrentTipIndex.Should().Be(start);

        vm.StopTipRotation();
    }

    [AvaloniaFact]
    public async Task AnimatedAdvance_AfterLeavingPage_LeavesOpacityVisible()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        var start = vm.CurrentTipIndex;

        var rotation = vm.AdvanceTipAnimatedAsync();
        vm.StopTipRotation();
        await rotation;

        vm.CurrentTipIndex.Should().Be(start, "离开页面后中途的淡入不应再推进内容");
        vm.TipOpacity.Should().Be(1d, "中断的动画也必须把不透明度还回去");

        // 再进页面时提示必须是可见的
        vm.StartTipRotation();
        vm.TipOpacity.Should().Be(1d);
        vm.StopTipRotation();
    }

    [AvaloniaFact]
    public void TimerInterval_IsEightSeconds()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();

        vm.TipTimerInterval.Should().Be(TimeSpan.FromSeconds(8));

        vm.StopTipRotation();
    }

    [AvaloniaFact]
    public void HasGenerated_StopsTimer_AndClearingItRestarts()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();

        vm.HasGenerated = true;
        vm.IsTipTimerRunning.Should().BeFalse("欢迎卡整块隐藏后不必继续轮换");

        vm.HasGenerated = false;
        vm.IsTipTimerRunning.Should().BeTrue("回到空态后恢复轮换");

        vm.StopTipRotation();
    }

    [AvaloniaFact]
    public void HasGenerated_ClearsPauseState_SoRotationCannotSilentlyStall()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();

        // 指针停在提示上（暂停）时生成座位安排：欢迎卡隐藏不会补发 PointerExited
        vm.PauseTipRotation();
        vm.HasGenerated = true;
        vm.HasGenerated = false;

        vm.IsTipPaused.Should().BeFalse();
        vm.IsTipTimerRunning.Should().BeTrue("回到空态必须能重新启表，否则轮换静默停摆");

        vm.StopTipRotation();
    }

    [AvaloniaFact]
    public void LeavePage_StopsTimer()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        vm.IsTipTimerRunning.Should().BeTrue();

        vm.StopTipRotation();

        vm.IsTipTimerRunning.Should().BeFalse();
        vm.IsTipPaused.Should().BeFalse();
    }

    [AvaloniaFact]
    public void HasGenerated_WhileOffPage_DoesNotStartTimer()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => TipItems(2);
        vm.StartTipRotation();
        vm.StopTipRotation();

        vm.HasGenerated = true;
        vm.HasGenerated = false;

        vm.IsTipTimerRunning.Should().BeFalse("离开页面后状态变化不应重启定时器");
    }

    [AvaloniaFact]
    public void Start_RefreshesTipsOnEveryEnter()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => [new TipItem("v1", "第一版", null)];
        vm.StartTipRotation();
        vm.CurrentTipText.Should().Be("第一版");

        // 模拟运行时切换语言：重新进入页面应重读数据
        vm.TipLoaderOverride = () => [new TipItem("v1", "second edition", null)];
        vm.StopTipRotation();
        vm.StartTipRotation();

        vm.CurrentTipText.Should().Be("second edition");
    }

    [AvaloniaFact]
    public void CurrentTipText_ReplacesKnownPlaceholders()
    {
        var vm = CreateVm();
        vm.TipLoaderOverride = () => [new TipItem("t", "版本 {appVersion} 时间 {time} 未知 {foo}", null)];

        vm.StartTipRotation();

        vm.CurrentTipText.Should().NotContain(TipCatalog.AppVersionToken);
        vm.CurrentTipText.Should().NotContain(TipCatalog.TimeToken);
        vm.CurrentTipText.Should().Contain("{foo}", "未知占位符原样保留");
    }
}
