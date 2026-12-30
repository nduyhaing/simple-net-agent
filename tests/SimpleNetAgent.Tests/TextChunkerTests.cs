using SimpleNetAgent.Knowledge;

namespace SimpleNetAgent.Tests;

public class TextChunkerTests
{
    [Fact]
    public void Short_text_stays_whole() => Assert.Equal(["hello world"], TextChunker.Split("  hello world \r\n"));

    [Fact]
    public void Blank_text_gives_nothing() => Assert.Empty(TextChunker.Split(" \n "));

    [Fact]
    public void Prefers_paragraph_breaks()
    {
        var first = new string('a', 70);
        Assert.Equal(first, TextChunker.Split($"{first}\n\n{new string('b', 70)}", size: 100, overlap: 0)[0]);
    }

    [Theory]
    [InlineData(100, 20)]
    [InlineData(50, 0)]
    public void Covers_every_word_within_the_size_limit(int size, int overlap)
    {
        var words = Enumerable.Range(0, 400).Select(i => $"w{i}").ToArray();
        var chunks = TextChunker.Split(string.Join(' ', words), size, overlap);

        Assert.All(chunks, c => Assert.True(c.Length <= size));
        Assert.Empty(words.Except(chunks.SelectMany(c => c.Split(' '))));
    }

    [Fact]
    public void Text_without_breaks_still_ends() =>
        Assert.Equal(1000, TextChunker.Split(new string('x', 1000), 100, 0).Sum(c => c.Length));
}
