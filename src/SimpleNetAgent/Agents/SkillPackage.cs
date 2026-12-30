using System.IO.Compression;
using System.Text;

namespace SimpleNetAgent.Agents;

/// <summary>
/// A skill: written know-how an agent loads only when it needs it. It comes as a SKILL.md file, or as a zip
/// archive with SKILL.md and other text files. Scripts in an archive are only ever read, never run.
/// </summary>
public sealed record SkillPackage(string Name, string Description, string Body, IReadOnlyDictionary<string, string> Files)
{
    private const int MaxFiles = 100;
    private const int MaxFileBytes = 200_000;
    private const int MaxTotalBytes = 2_000_000;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>Throws <see cref="FormatException"/>, with a message for people, when the file is not a usable skill.</summary>
    public static SkillPackage Read(byte[] content) =>
        content.AsSpan().StartsWith("PK"u8) ? ReadZip(content)
        : content.Length > MaxFileBytes ? throw new FormatException("SKILL.md is too large.")
        : Parse(Decode(content) ?? throw new FormatException("Use a SKILL.md file or a zip archive that contains one."), new Dictionary<string, string>());

    private static SkillPackage ReadZip(byte[] content)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            var entries = archive.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            if (entries.Count > MaxFiles) throw new FormatException($"A skill can have at most {MaxFiles} files.");

            // The skill may sit in a folder of its own; paths then count from there.
            var main = entries.Where(e => e.Name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)).MinBy(e => e.FullName.Count(c => c == '/'))
                ?? throw new FormatException("The archive has no SKILL.md.");
            var root = main.FullName[..^main.Name.Length];

            var budget = MaxTotalBytes;
            var body = Decode(Unpack(main, ref budget)) ?? throw new FormatException("SKILL.md is not UTF-8 text.");
            var files = new Dictionary<string, string>();
            foreach (var entry in entries.Where(e => e != main && e.FullName.StartsWith(root, StringComparison.Ordinal)))
                if (Decode(Unpack(entry, ref budget)) is { } text) // Pictures and other binary files are left out.
                    files[entry.FullName[root.Length..]] = text;
            return Parse(body, files);
        }
        catch (InvalidDataException ex)
        {
            throw new FormatException("The archive is damaged.", ex);
        }
    }

    /// <summary>The skill as a zip archive that <see cref="Read"/> accepts again.</summary>
    public byte[] ToZip()
    {
        using var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            // As block text, a value needs no quoting, whatever characters it has.
            Add("SKILL.md", $"---\nname: >-\n  {Name}\ndescription: >-\n  {Description}\n---\n\n{Body}\n");
            // A path that leads out of the archive could overwrite other files where it is unpacked.
            foreach (var (path, text) in Files.Where(f => !f.Key.Contains(':') && f.Key.Split('/', '\\').All(part => part is not ("" or "." or ".."))))
                Add(path, text);

            void Add(string path, string text)
            {
                using var stream = archive.CreateEntry(path).Open();
                stream.Write(StrictUtf8.GetBytes(text));
            }
        }
        return result.ToArray();
    }

    /// <summary>Counts the bytes that really come out, because the sizes an archive claims can be false.</summary>
    private static byte[] Unpack(ZipArchiveEntry entry, ref int budget)
    {
        using var stream = entry.Open();
        var limit = Math.Min(MaxFileBytes, budget);
        var buffer = new byte[limit + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > limit) throw new FormatException($"{entry.Name} is too large, or the whole skill is.");
        budget -= length;
        return buffer[..length];
    }

    private static string? Decode(byte[] content)
    {
        try
        {
            var text = StrictUtf8.GetString(content).TrimStart('\uFEFF');
            return text.Contains('\0') ? null : text.ReplaceLineEndings("\n");
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static SkillPackage Parse(string text, IReadOnlyDictionary<string, string> files)
    {
        var lines = text.Split('\n');
        var end = lines[0].TrimEnd() == "---" ? Array.FindIndex(lines, 1, line => line.TrimEnd() == "---") : -1;
        if (end < 0) throw new FormatException("SKILL.md must start with a header between two lines of ---.");

        var name = Header(lines[1..end], "name");
        var description = Header(lines[1..end], "description");
        if (name.Length is 0 or > 100) throw new FormatException("The header of SKILL.md needs a name of at most 100 characters.");
        if (description.Length is 0 or > 2000) throw new FormatException("The header of SKILL.md needs a description of at most 2,000 characters.");
        return new SkillPackage(name, description, string.Join('\n', lines[(end + 1)..]).Trim(), files);
    }

    /// <summary>Reads one value: the small part of YAML that skill headers use, including text folded over several lines.</summary>
    private static string Header(string[] lines, string key)
    {
        var at = Array.FindIndex(lines, line => line.StartsWith(key + ":", StringComparison.Ordinal));
        if (at < 0) return "";
        var value = lines[at][(key.Length + 1)..].Trim();
        var block = value is ">" or "|" or ">-" or "|-" or ">+" or "|+";
        if (block) value = "";
        var more = lines.Skip(at + 1).TakeWhile(line => line.Length == 0 || char.IsWhiteSpace(line[0])).Select(line => line.Trim());
        value = string.Join(' ', more.Prepend(value).Where(part => part.Length > 0));
        return !block && value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[1..^1] : value;
    }
}
