namespace SimpleNetAgent.Knowledge;

public static class TextChunker
{
    /// <summary>
    /// Cuts text into overlapping pieces of at most <paramref name="size"/> characters, preferring
    /// to end at a paragraph, then a line, a sentence or a word.
    /// </summary>
    public static List<string> Split(string text, int size = 1000, int overlap = 150)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 2);
        ArgumentOutOfRangeException.ThrowIfNegative(overlap);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(overlap, size / 2);

        text = text.Replace("\r\n", "\n").Trim();
        var chunks = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(start + size, text.Length);
            if (end < text.Length)
                end = FindBreak(text, start + size / 2, end);

            var chunk = text[start..end].Trim();
            if (chunk.Length > 0)
                chunks.Add(chunk);
            if (end == text.Length)
                break;
            start = end - overlap;
        }
        return chunks;
    }

    private static int FindBreak(string text, int from, int to)
    {
        foreach (var separator in (string[])["\n\n", "\n", ". ", " "])
        {
            var at = text.LastIndexOf(separator, to - 1, to - from, StringComparison.Ordinal);
            if (at >= 0)
                return at + separator.Length;
        }
        return to;
    }
}
