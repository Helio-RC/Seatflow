using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;
using SeatFlow.Presentation.Avalonia.Helpers;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Tokens;
using Microsoft.Extensions.Logging;

namespace SeatFlow.Presentation.Avalonia.ViewModels;

/// <summary>
/// 排座工作台空态底部提示的轮换显示。
/// <para>
/// 内容由嵌入资源 <c>Data/tips.json</c> 定义（见 <see cref="TipCatalog"/>）。
/// 进入页面时重读（顺带解决 WASM 运行时切语言）、随机起点、顺序循环、每条停留 8 秒；
/// 指针停留在提示上时暂停计时，页面离开或生成座位安排后停表。
/// </para>
/// </summary>
public partial class SeatingArrangementViewModel
{
    /// <summary>每条提示的停留时长。</summary>
    private static readonly TimeSpan TipInterval = TimeSpan.FromSeconds(8);

    /// <summary>无图标时的回退值（配合 <see cref="CurrentTipHasIcon"/> 隐藏显示）。</summary>
    private static readonly Icon FallbackTipIcon = Icon.Lightbulb;

    private IReadOnlyList<TipItem> _tips = [];
    private int _tipIndex = -1;
    private DispatcherTimer? _tipTimer;
    private bool _tipActive;
    private bool _tipPaused;
    private bool _tipRotating;
    /// <summary>轮换代次：页面离开 / 重新进入时递增，使在途的淡入淡出回调失效。</summary>
    private int _tipGeneration;

    /// <summary>测试注入点：替换 tips.json 的读取（默认为 <see cref="TipCatalog.Load"/>）。</summary>
    internal Func<IReadOnlyList<TipItem>>? TipLoaderOverride { get; set; }

    /// <summary>当前提示文案（占位符已替换）。</summary>
    [ObservableProperty]
    public partial string CurrentTipText { get; set; } = Resources.Seating_GenerateHoldInlineTip;

    /// <summary>当前提示图标；无图标时该值无意义，由 <see cref="CurrentTipHasIcon"/> 控制是否显示。</summary>
    [ObservableProperty]
    public partial Icon CurrentTipIcon { get; set; } = FallbackTipIcon;

    /// <summary>当前提示是否带图标（图标槽位始终占位，仅隐藏图形，避免文本横移）。</summary>
    [ObservableProperty]
    public partial bool CurrentTipHasIcon { get; set; }

    /// <summary>提示行不透明度：0→1 配合 XAML 的 120ms DoubleTransition 形成淡入淡出。</summary>
    [ObservableProperty]
    public partial double TipOpacity { get; set; } = 1d;

    /// <summary>当前提示条数（测试与诊断用）。</summary>
    internal int TipCount => _tips.Count;
    /// <summary>当前提示索引（测试与诊断用；无数据时为 -1）。</summary>
    internal int CurrentTipIndex => _tipIndex;

    /// <summary>轮换定时器是否在跑（测试用）。</summary>
    internal bool IsTipTimerRunning => _tipTimer?.IsEnabled == true;

    /// <summary>当前轮换间隔（测试用；未启表时为 <c>null</c>）。</summary>
    internal TimeSpan? TipTimerInterval => _tipTimer?.Interval;

    /// <summary>是否因指针停留而暂停（测试用）。</summary>
    internal bool IsTipPaused => _tipPaused;

    /// <summary>进入页面：重读提示、随机起点、必要时启表（<see cref="OnEnterAsync"/> 调用）。</summary>
    internal void StartTipRotation()
    {
        _tipActive = true;
        _tipPaused = false;
        _tipRotating = false;
        _tipGeneration++;
        TipOpacity = 1d;

        _tips = TipLoaderOverride?.Invoke() ?? TipCatalog.Load(_logger);

        // 数据缺失/为空：保留 resx 原文案兜底，不留空白，也不启表。
        if (_tips.Count == 0)
        {
            _tipIndex = -1;
            CurrentTipHasIcon = false;
            CurrentTipText = Resources.Seating_GenerateHoldInlineTip;
            StopTipTimer();
            return;
        }

        _tipIndex = Random.Shared.Next(_tips.Count);
        ApplyCurrentTip();
        RestartTipTimer();
    }

    /// <summary>离开页面：停表并使在途动画失效（<see cref="OnLeaveAsync"/> 调用）。</summary>
    internal void StopTipRotation()
    {
        _tipActive = false;
        _tipPaused = false;
        _tipRotating = false;
        _tipGeneration++;
        StopTipTimer();
    }

    /// <summary>指针进入提示区：暂停计时（不重置索引）。</summary>
    internal void PauseTipRotation()
    {
        if (!_tipActive || _tipPaused)
            return;

        _tipPaused = true;
        StopTipTimer();
    }

    /// <summary>指针离开提示区：恢复计时（重新计满一轮）。</summary>
    internal void ResumeTipRotation()
    {
        if (!_tipActive || !_tipPaused)
            return;

        _tipPaused = false;
        RestartTipTimer();
    }

    /// <summary>顺序推进到下一条并立即应用（不含淡入淡出，测试可直接调用）。</summary>
    internal void AdvanceTipStep()
    {
        if (_tips.Count <= 1)
            return;

        _tipIndex = (_tipIndex + 1) % _tips.Count;
        ApplyCurrentTip();
    }

    private void ApplyCurrentTip()
    {
        if (_tips.Count == 0)
            return;

        if (_tipIndex < 0 || _tipIndex >= _tips.Count)
            _tipIndex = 0;

        var tip = _tips[_tipIndex];
        CurrentTipHasIcon = tip.Icon.HasValue;
        if (tip.Icon is { } icon)
            CurrentTipIcon = icon;

        // {time} 每次应用时重算，避免轮换到第二遍时显示过期时间。
        CurrentTipText = TipCatalog.ApplyPlaceholders(tip.Text, VersionInfo.Version, DateTimeOffset.Now);
    }

    private async void OnTipTimerTick(object? sender, EventArgs e) => await AdvanceTipAnimatedAsync();

    /// <summary>
    /// 淡出 → 换文案 → 淡入。时长取 <see cref="MotionTokens.Quick"/>，与 XAML 的
    /// <c>DoubleTransition</c> 一致；测试可直接调用来验证编排（无需等 8 秒）。
    /// </summary>
    internal async Task AdvanceTipAnimatedAsync()
    {
        if (!_tipActive || _tipPaused || _tipRotating || _tips.Count <= 1)
            return;

        _tipRotating = true;
        var generation = _tipGeneration;
        try
        {
            TipOpacity = 0d;
            await Task.Delay(MotionTokens.Quick);

            if (generation == _tipGeneration && _tipActive && !_tipPaused)
                AdvanceTipStep();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "提示轮换动画失败");
        }
        finally
        {
            // 后置条件：无论提前返回、暂停打断还是异常，都必须回到可见，
            // 否则提示会滞留为透明（内容靠不透明度承载，透明等于整行消失）。
            TipOpacity = 1d;
            _tipRotating = false;
        }
    }

    /// <summary>生成座位安排后欢迎卡整体隐藏，停表；回到空态再启。</summary>
    partial void OnHasGeneratedChanged(bool value)
    {
        if (!_tipActive)
            return;

        // 欢迎卡隐藏期间指针不会补发 PointerExited，暂停态必须清掉，
        // 否则回到空态时 RestartTipTimer 会被 _tipPaused 拦下、轮换静默停摆。
        _tipPaused = false;

        if (value)
            StopTipTimer();
        else
            RestartTipTimer();
    }

    private void RestartTipTimer()
    {
        StopTipTimer();

        // 单条、暂停中、已生成状态都不需要定时器。
        if (!_tipActive || _tipPaused || HasGenerated || _tips.Count <= 1)
            return;

        _tipTimer = new DispatcherTimer { Interval = TipInterval };
        _tipTimer.Tick += OnTipTimerTick;
        _tipTimer.Start();
    }

    private void StopTipTimer()
    {
        if (_tipTimer is null)
            return;

        _tipTimer.Stop();
        _tipTimer.Tick -= OnTipTimerTick;
        _tipTimer = null;
    }
}
