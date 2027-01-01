using KotobaSenpai.Core.Llm;

namespace KotobaSenpai.Core.Tests.Llm;

/// <summary>
/// The wire form of <see cref="UiRestoreOutcome"/> is part of the agent CLI contract, so the enum
/// and wire values must stay a bijection.
/// </summary>
public sealed class UiRestoreOutcomeTests
{
    [Fact]
    public void Every_member_round_trips_through_its_wire_value()
    {
        foreach (var member in Enum.GetValues<UiRestoreOutcome>())
        {
            var wire = member.ToWire();
            Assert.False(string.IsNullOrWhiteSpace(wire));
            Assert.Equal(member, UiRestoreOutcomes.TryParseWire(wire));
        }
    }

    [Fact]
    public void Wire_values_are_unique_and_lower_snake_case()
    {
        var wires = Enum.GetValues<UiRestoreOutcome>().Select(outcome => outcome.ToWire()).ToArray();

        Assert.Equal(wires.Length, wires.Distinct(StringComparer.Ordinal).Count());
        Assert.All(wires, wire => Assert.Matches("^[a-z][a-z0-9]*(_[a-z0-9]+)*$", wire));
    }

    [Fact]
    public void Unknown_wire_values_do_not_map_to_a_valid_outcome()
    {
        Assert.Null(UiRestoreOutcomes.TryParseWire(null));
        Assert.Null(UiRestoreOutcomes.TryParseWire(""));
        Assert.Null(UiRestoreOutcomes.TryParseWire("unknown"));
        Assert.Null(UiRestoreOutcomes.TryParseWire("RESTORED"));
    }
}
