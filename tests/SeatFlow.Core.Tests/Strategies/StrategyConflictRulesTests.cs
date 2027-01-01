namespace SeatFlow.Core.Tests.Strategies;

public class StrategyConflictRulesTests
{
    [Fact]
    public void BuildConflictMap_IsSymmetricAndOnlyKeepsKnownIds()
    {
        var entries = new[]
        {
            new StrategyConflictEntry("RowShift", 90, ["RandomFill", "Missing"]),
            new StrategyConflictEntry("RandomFill", 1, []),
            new StrategyConflictEntry("FrontRowRotation", 50, [])
        };

        var map = StrategyConflictRules.BuildConflictMap(entries);

        map["RowShift"].Should().BeEquivalentTo(["RandomFill"]);
        map["RandomFill"].Should().BeEquivalentTo(["RowShift"]);
        map["FrontRowRotation"].Should().BeEmpty();
        map.Values.SelectMany(v => v).Should().NotContain("Missing");
    }

    [Fact]
    public void ResolveDisabledStrategyIds_KeepsOriginalStrategyWhenOnlyOneDeclares()
    {
        var entries = new[]
        {
            new StrategyConflictEntry("RowShift", 90, ["RandomFill", "FrontRowRotation"]),
            new StrategyConflictEntry("RandomFill", 1, []),
            new StrategyConflictEntry("FrontRowRotation", 50, [])
        };

        var disabled = StrategyConflictRules.ResolveDisabledStrategyIds(
            entries,
            new HashSet<string> { "RowShift", "RandomFill", "FrontRowRotation" });

        disabled.Should().BeEquivalentTo(["RowShift"]);
    }

    [Fact]
    public void ResolveDisabledStrategyIds_WhenBothDeclare_KeepsHigherPriority()
    {
        var entries = new[]
        {
            new StrategyConflictEntry("A", 10, ["B"]),
            new StrategyConflictEntry("B", 20, ["A"])
        };

        var disabled = StrategyConflictRules.ResolveDisabledStrategyIds(
            entries,
            new HashSet<string> { "A", "B" });

        disabled.Should().BeEquivalentTo(["A"]);
    }

    [Fact]
    public void ResolveDisabledStrategyIds_WhenBothDeclareSamePriority_DisablesBoth()
    {
        var entries = new[]
        {
            new StrategyConflictEntry("A", 10, ["B"]),
            new StrategyConflictEntry("B", 10, ["A"])
        };

        var disabled = StrategyConflictRules.ResolveDisabledStrategyIds(
            entries,
            new HashSet<string> { "A", "B" });

        disabled.Should().BeEquivalentTo(["A", "B"]);
    }

    [Fact]
    public void ResolveDisabledStrategyIds_WithOnlyOneEnabled_DoesNothing()
    {
        var entries = new[]
        {
            new StrategyConflictEntry("RowShift", 90, ["RandomFill"]),
            new StrategyConflictEntry("RandomFill", 1, [])
        };

        var disabled = StrategyConflictRules.ResolveDisabledStrategyIds(
            entries,
            new HashSet<string> { "RowShift" });

        disabled.Should().BeEmpty();
    }

    [Fact]
    public void Resolve_ReturnsEffectiveAndConflictDisabledIds()
    {
        var entries = new[]
        {
            new StrategyConflictRules.StrategyActivationEntry("RowShift", 90, ["RandomFill"], true, true),
            new StrategyConflictRules.StrategyActivationEntry("RandomFill", 1, [], true, true),
            new StrategyConflictRules.StrategyActivationEntry("FrontRowRotation", 50, [], false, true),
            new StrategyConflictRules.StrategyActivationEntry("Hidden", 10, [], true, false)
        };

        var result = StrategyConflictRules.Resolve(entries);

        result.DisabledByConflictIds.Should().BeEquivalentTo(["RowShift"]);
        result.EffectiveEnabledIds.Should().BeEquivalentTo(["RandomFill"]);
    }

    [Fact]
    public void Resolve_SymmetricMap_PairsAreSeenOnce()
    {
        var entries = new[]
        {
            new StrategyConflictRules.StrategyActivationEntry("A", 10, ["B"], true, true),
            new StrategyConflictRules.StrategyActivationEntry("B", 20, ["A"], true, true)
        };

        var result = StrategyConflictRules.Resolve(entries);

        result.DisabledByConflictIds.Should().BeEquivalentTo(["A"]);
        result.EffectiveEnabledIds.Should().BeEquivalentTo(["B"]);
    }
}
