using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SeatFlow.Presentation.Avalonia.ViewModels;

/// <summary>
/// 侧栏策略列表中的单个策略项。追踪自身的优先级/启用状态变更。
/// 支持嵌套子项（依赖策略始终显示在宿主下方，用左侧竖线区分）。
/// </summary>
public partial class StrategyItemViewModel(
    string id,
    string displayName,
    string source,
    bool isBuiltIn,
    int priority,
    int defaultPriority,
    bool isEnabled,
    bool isIndependent = true,
    bool isDependentChild = false) : ObservableObject
{
    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public string Source { get; } = source;
    public bool IsBuiltIn { get; } = isBuiltIn;

    /// <summary>是否为独立策略（false 表示依赖策略，在 RandomFill 上下文中执行）。</summary>
    public bool IsIndependent { get; } = isIndependent;

    /// <summary>是否为依赖策略子项（在扁平列表中位于宿主下方）。</summary>
    public bool IsDependentChild { get; init; } = isDependentChild;

    /// <summary>依赖策略的宿主；宿主禁用时依赖策略不会执行。</summary>
    public StrategyItemViewModel? Host { get; init; }

    public int DefaultPriority { get; } = defaultPriority;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PriorityDisplay))]
    public partial int Priority { get; set; } = priority;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInactive))]
    [NotifyPropertyChangedFor(nameof(InactiveHint))]
    [NotifyPropertyChangedFor(nameof(EnableTooltipDisplay))]
    public partial bool IsEnabled { get; set; } = isEnabled;

    [ObservableProperty]
    public partial bool HasChanges { get; set; }

    /// <summary>子策略列表（依赖策略始终显示在宿主下方）。</summary>
    [ObservableProperty]
    public partial ObservableCollection<StrategyItemViewModel>? Children { get; set; }

    /// <summary>是否有子策略（用于 UI 竖线显示判断）。</summary>
    public bool HasChildren => Children is { Count: > 0 };

    /// <summary>是否显示左侧竖线（宿主或有依赖子项）。</summary>
    public bool ShowLeftBar => HasChildren || IsDependentChild;

    /// <summary>依赖策略是否因宿主（RandomFill）禁用而不生效。</summary>
    public bool IsBlockedByHost => !IsIndependent && Host is { IsEnabled: false };

    /// <summary>当前策略是否不会生效：自身禁用或宿主禁用。</summary>
    public bool IsInactive => !IsEnabled || IsBlockedByHost;

    /// <summary>禁用行的状态提示；宿主禁用优先于普通禁用文案。</summary>
    public string InactiveHint => IsBlockedByHost && IsEnabled
        ? Lang.Resources.Strategy_DependentHostDisabled
        : Lang.Resources.Common_Disabled;

    partial void OnPriorityChanged(int value) => HasChanges = true;
    partial void OnIsEnabledChanged(bool value) => HasChanges = true;

    public string PriorityDisplay => IsIndependent
        ? string.Format(Lang.Resources.Strategy_PipelinePriorityFmt, Priority)
        : string.Format(Lang.Resources.Strategy_ContextPriorityFmt, Priority);
    public string EnableTooltipDisplay => IsBlockedByHost && IsEnabled
        ? Lang.Resources.Strategy_DependentHostDisabled
        : IsEnabled ? Lang.Resources.Common_Enabled : Lang.Resources.Common_Disabled;

    /// <summary>宿主启用状态变化时刷新依赖策略的禁用外观。</summary>
    public void NotifyHostEnabledChanged()
    {
        OnPropertyChanged(nameof(IsBlockedByHost));
        OnPropertyChanged(nameof(IsInactive));
        OnPropertyChanged(nameof(InactiveHint));
        OnPropertyChanged(nameof(EnableTooltipDisplay));
    }

    public void MarkClean() => HasChanges = false;
}
