namespace SeatFlow.Application.Tests.Services;

public class StrategyActivationEntryBuilderTests
{
    [Fact]
    public void Build_IncludesDependentsAndResolvesTheirConflicts()
    {
        var independent = Substitute.For<ISeatingStrategy>();
        independent.Id.Returns("A");
        independent.Priority.Returns(10);
        independent.IsEnabled.Returns(true);

        var dependent = Substitute.For<IDependentSeatingStrategy>();
        dependent.Id.Returns("D");
        dependent.Priority.Returns(5);
        dependent.IsEnabled.Returns(true);

        var manifests = new Dictionary<string, StrategyManifest>
        {
            ["A"] = new StrategyManifest { Id = "A" },
            ["D"] = new StrategyManifest { Id = "D", ExclusiveWith = ["A"] }
        };

        var entries = StrategyActivationEntryBuilder.Build([independent], [dependent], manifests);

        entries.Should().Contain(e => e.Id == "D" && e.ExclusiveWith.Contains("A"));
        var resolution = StrategyConflictRules.Resolve(entries);
        resolution.DisabledByConflictIds.Should().BeEquivalentTo(["D"]);
        resolution.EffectiveEnabledIds.Should().BeEquivalentTo(["A"]);
    }
}
