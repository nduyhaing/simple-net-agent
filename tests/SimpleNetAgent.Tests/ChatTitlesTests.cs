using SimpleNetAgent.Agents;

namespace SimpleNetAgent.Tests;

public class ChatTitlesTests
{
    [Theory]
    [InlineData("Weather in Hue", "Weather in Hue")]
    [InlineData("\n\"Weather in Hue.\"\nMore text", "Weather in Hue")]
    [InlineData("**Title: Weather in Hue**", "Weather in Hue")]
    [InlineData("# Thời tiết ở Huế", "Thời tiết ở Huế")]
    [InlineData(" \n ", null)]
    [InlineData("\"\"", null)]
    public void Model_replies_are_tidied(string reply, string? expected) => Assert.Equal(expected, ChatTitles.Clean(reply));

    [Fact]
    public void Long_titles_are_cut()
    {
        Assert.Equal(60, ChatTitles.Clean(new string('a', 200))!.Length);
        Assert.Equal("one two", ChatTitles.FromQuestion("one\ntwo "));
        Assert.EndsWith("…", ChatTitles.FromQuestion(new string('a', 61)));
    }
}
