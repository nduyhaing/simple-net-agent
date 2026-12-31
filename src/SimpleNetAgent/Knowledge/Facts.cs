using System.Text;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Knowledge;

/// <summary>Reads what a model found in a passage: one connection per line, as "thing | relation | thing".</summary>
public static class Facts
{
    private const int MaxFacts = 30;
    private const int MaxLength = 120;

    /// <summary>
    /// Keeps only connections between things the passage itself names, because models add things from their own
    /// memory or repeat the example they were given.
    /// </summary>
    public static List<Fact> Parse(string reply, string passage)
    {
        var known = Key(passage).Split(' ').ToHashSet();
        var facts = new List<Fact>();
        var seen = new HashSet<string>();
        foreach (var line in reply.Split('\n'))
        {
            if (line.Trim().Trim('|').Split('|') is not [var from, var relation, var to]) continue;
            var fact = new Fact(Clean(from), Clean(relation), Clean(to));
            var (fromKey, toKey) = (Key(fact.Subject), Key(fact.Object));
            if (fact.Relation.Length is 0 or > MaxLength || fromKey == toKey || !IsKnown(fact.Subject, fromKey) || !IsKnown(fact.Object, toKey)) continue;
            if (seen.Add($"{fromKey}|{Key(fact.Relation)}|{toKey}")) facts.Add(fact);
            if (facts.Count == MaxFacts) break;
        }
        return facts;

        bool IsKnown(string name, string key) => key.Length > 0 && name.Length <= MaxLength && key.Split(' ').All(known.Contains);
    }

    /// <summary>How a name is compared: lower case words without punctuation, so "ACME, Inc." equals "Acme Inc".</summary>
    public static string Key(string name)
    {
        var key = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark) key.Append(c);
            else if (key.Length > 0 && key[^1] != ' ') key.Append(' ');
        }
        return key.ToString().TrimEnd();
    }

    private static string Clean(string part)
    {
        var text = part.Replace("\0", "").Trim().Trim('*', '_', '`', '"').Trim();
        // The first part may still carry the bullet or number of a list.
        if (text.StartsWith("- ") || text.StartsWith("* ") || text.StartsWith("• ")) return text[2..].Trim(' ', '*');
        var dot = text.IndexOf(". ", StringComparison.Ordinal);
        return dot is 1 or 2 && text[..dot].All(char.IsAsciiDigit) ? text[(dot + 2)..].Trim(' ', '*') : text;
    }
}
