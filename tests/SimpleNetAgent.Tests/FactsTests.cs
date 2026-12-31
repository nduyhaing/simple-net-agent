using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;

namespace SimpleNetAgent.Tests;

public class FactsTests
{
    private const string Passage = "Lan Pham leads the Orion project. Orion runs at ACME, Inc. in Đà Nẵng since 2024.";

    [Theory]
    [InlineData("Lan Pham | leads | Orion")]
    [InlineData("| Lan Pham | leads | Orion |")]
    [InlineData("- **Lan Pham** | leads | \"Orion\"")]
    [InlineData("1. Lan Pham | leads | Orion")]
    public void Common_ways_to_write_a_line_are_understood(string line) =>
        Assert.Equal([new Fact("Lan Pham", "leads", "Orion")], Facts.Parse(line, Passage));

    [Theory]
    [InlineData("NONE")]
    [InlineData("Lan Pham leads Orion")]
    [InlineData("Lan Pham | leads")]
    [InlineData("a | b | c | d")]
    [InlineData("Orion | is | orion")]
    [InlineData("Lan Pham | | Orion")]
    [InlineData("thing | relation | thing")]
    [InlineData("--- | --- | ---")]
    public void Other_lines_are_ignored(string line) => Assert.Empty(Facts.Parse(line, Passage));

    [Fact]
    public void Things_the_passage_does_not_name_are_dropped() => Assert.Equal(
        [new Fact("Orion", "is in", "Đà Nẵng")],
        Facts.Parse("Marie Curie | led | Orion\nOrion | is in | Đà Nẵng\nLan Pham | lives in | Hanoi", Passage));

    [Fact]
    public void The_same_connection_counts_once() =>
        Assert.Single(Facts.Parse("Orion | runs at | ACME, Inc.\nORION | Runs at | acme inc", Passage));

    [Fact]
    public void There_is_a_limit()
    {
        var names = Enumerable.Range(0, 100).Select(i => $"n{i}").ToArray();
        Assert.Equal(30, Facts.Parse(string.Join('\n', names.Skip(1).Select(n => $"n0 | knows | {n}")), string.Join(' ', names)).Count);
    }

    [Theory]
    [InlineData("ACME, Inc.", "acme inc")]
    [InlineData("  Đà   Nẵng! ", "đà nẵng")]
    [InlineData("ZX-4037", "zx 4037")]
    [InlineData("...", "")]
    public void Names_are_compared_without_case_and_punctuation(string name, string key) => Assert.Equal(key, Facts.Key(name));

    [Fact]
    public void Accents_typed_in_two_ways_are_the_same() =>
        Assert.Equal(Facts.Key("Đà Nẵng"), Facts.Key("Đà Nẵng".Normalize(System.Text.NormalizationForm.FormD)));
}
