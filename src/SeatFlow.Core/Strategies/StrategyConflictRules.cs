using SeatFlow.Core.Models;

namespace SeatFlow.Core.Strategies;

/// <summary>
/// 策略互斥声明条目。用于从 manifest / 展示信息构建对称互斥图并做归一化。
/// </summary>
public sealed record StrategyConflictEntry(
    string Id,
    int Priority,
    IReadOnlyCollection<string> ExclusiveWith);

/// <summary>
/// 通用策略互斥规则。互斥关系是对称的：A 声明与 B 互斥，则 B 也与 A 互斥。
/// </summary>
public static class StrategyConflictRules
{
    /// <summary>
    /// 策略启用状态快照，供统一解析有效策略与互斥关闭结果。
    /// 包含依赖策略；互斥解析不区分独立/依赖。
    /// </summary>
    public sealed record StrategyActivationEntry(
        string Id,
        int Priority,
        IReadOnlyCollection<string> ExclusiveWith,
        bool IsEnabled,
        bool IsVisible);

    /// <summary>
    /// 统一解析结果：最终生效的策略与因互斥被关闭的策略。
    /// </summary>
    public sealed record StrategyExecutionResolution(
        IReadOnlySet<string> EffectiveEnabledIds,
        IReadOnlySet<string> DisabledByConflictIds);

    /// <summary>
    /// 统一解析全部策略的启用结果。不可见策略不参与互斥，也不进入生效集合。
    /// </summary>
    public static StrategyExecutionResolution Resolve(IEnumerable<StrategyActivationEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var visibleEntries = entries.Where(e => e.IsVisible).ToList();
        var conflictEntries = visibleEntries
            .Select(e => new StrategyConflictEntry(e.Id, e.Priority, e.ExclusiveWith))
            .ToList();
        var enabledIds = visibleEntries
            .Where(e => e.IsEnabled)
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        var disabledIds = ResolveDisabledStrategyIds(conflictEntries, enabledIds);
        var effectiveIds = enabledIds
            .Where(id => !disabledIds.Contains(id))
            .ToHashSet(StringComparer.Ordinal);

        return new StrategyExecutionResolution(effectiveIds, disabledIds);
    }

    /// <summary>
    /// 从 StrategyDisplayInfo 构建激活状态快照（UI 与 Application 的只读查询共用）。
    /// </summary>
    public static IReadOnlyList<StrategyActivationEntry> CreateActivationEntries(
        IEnumerable<StrategyDisplayInfo> infos)
    {
        ArgumentNullException.ThrowIfNull(infos);
        return [.. infos.Select(i => new StrategyActivationEntry(
            i.Id,
            i.Priority,
            i.ExclusiveWith,
            i.IsEnabled,
            i.Visible))];
    }

    /// <summary>
    /// 构建对称互斥图。只包含 <paramref name="entries"/> 中实际存在的策略 ID。
    /// </summary>
    public static IReadOnlyDictionary<string, HashSet<string>> BuildConflictMap(
        IEnumerable<StrategyConflictEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var list = entries.ToList();
        var map = list
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);

        foreach (var entry in list)
        {
            foreach (var other in entry.ExclusiveWith)
            {
                if (string.IsNullOrWhiteSpace(other)
                    || string.Equals(other, entry.Id, StringComparison.Ordinal)
                    || !map.ContainsKey(other))
                {
                    continue;
                }

                map[entry.Id].Add(other);
                map[other].Add(entry.Id);
            }
        }

        return map;
    }

    /// <summary>
    /// 载入外部配置时的归一化：对已同时启用的互斥策略，返回应被关闭的策略 ID。
    /// 规则：
    /// <list type="bullet">
    /// <item>仅一方声明互斥时，关闭声明方（保留原有策略）。</item>
    /// <item>双方都声明时，关闭优先级较低的一方；优先级也相同则双方都关闭。</item>
    /// </list>
    /// </summary>
    public static HashSet<string> ResolveDisabledStrategyIds(
        IEnumerable<StrategyConflictEntry> entries,
        IReadOnlySet<string> enabledIds)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(enabledIds);

        var list = entries.ToList();
        var byId = list
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var disable = new HashSet<string>(StringComparer.Ordinal);
        var seenPairs = new HashSet<(string A, string B)>();

        foreach (var entry in list)
        {
            if (!enabledIds.Contains(entry.Id)) continue;

            foreach (var otherId in entry.ExclusiveWith)
            {
                if (string.Equals(otherId, entry.Id, StringComparison.Ordinal)) continue;
                if (!enabledIds.Contains(otherId) || !byId.TryGetValue(otherId, out var other)) continue;

                var pair = string.CompareOrdinal(entry.Id, otherId) < 0
                    ? (entry.Id, otherId)
                    : (otherId, entry.Id);
                if (!seenPairs.Add(pair)) continue;

                var otherDeclares = other.ExclusiveWith.Contains(entry.Id, StringComparer.Ordinal);

                if (!otherDeclares)
                {
                    disable.Add(entry.Id);
                }
                else
                {
                    // 双方都声明互斥：保留优先级较高者；同优先级则双方都关闭。
                    if (entry.Priority > other.Priority)
                        disable.Add(other.Id);
                    else if (other.Priority > entry.Priority)
                        disable.Add(entry.Id);
                    else
                    {
                        disable.Add(entry.Id);
                        disable.Add(other.Id);
                    }
                }
            }
        }

        return disable;
    }
}
