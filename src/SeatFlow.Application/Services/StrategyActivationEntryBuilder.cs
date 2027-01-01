using SeatFlow.Core.Models;
using SeatFlow.Core.Strategies;

namespace SeatFlow.Application.Services;

/// <summary>
/// 把独立策略与依赖策略统一转换为互斥解析输入，确保 Application 的归一化纳入依赖策略。
/// </summary>
internal static class StrategyActivationEntryBuilder
{
    public static IReadOnlyList<StrategyConflictRules.StrategyActivationEntry> Build(
        IEnumerable<ISeatingStrategy> strategies,
        IEnumerable<IDependentSeatingStrategy> dependents,
        IReadOnlyDictionary<string, StrategyManifest> manifests)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(dependents);
        ArgumentNullException.ThrowIfNull(manifests);

        var entries = new List<StrategyConflictRules.StrategyActivationEntry>();
        foreach (var strategy in strategies)
            entries.Add(Create(strategy.Id, strategy.Priority, strategy.IsEnabled, manifests));
        foreach (var dependent in dependents)
            entries.Add(Create(dependent.Id, dependent.Priority, dependent.IsEnabled, manifests));
        return entries;
    }

    private static StrategyConflictRules.StrategyActivationEntry Create(
        string id,
        int priority,
        bool isEnabled,
        IReadOnlyDictionary<string, StrategyManifest> manifests)
    {
        var exclusiveWith = manifests.TryGetValue(id, out var manifest)
            && manifest.ExclusiveWith is { Count: > 0 }
                ? manifest.ExclusiveWith
                : [];
        return new StrategyConflictRules.StrategyActivationEntry(
            id,
            priority,
            exclusiveWith,
            isEnabled,
            IsVisible: true);
    }
}
