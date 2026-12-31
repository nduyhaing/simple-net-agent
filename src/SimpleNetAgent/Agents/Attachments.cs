using System.Text;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;

namespace SimpleNetAgent.Agents;

/// <summary>Files people add to a question: pictures go to the model as they are, everything else as text.</summary>
public static class Attachments
{
    public const int MaxFiles = 5;
    public const int MaxBytes = 10_000_000;
    private const int MaxPictures = 4;

    public sealed record Input(string? Name, byte[]? Data);

    /// <summary>Throws <see cref="FormatException"/>, with a message for people, when a file cannot be used.</summary>
    public static List<Attachment> Read(IReadOnlyList<Input> files)
    {
        if (files.Count > MaxFiles)
            throw new FormatException($"A question can have at most {MaxFiles} files.");
        if (files.Sum(f => (long)(f.Data?.Length ?? 0)) > MaxBytes)
            throw new FormatException($"The files of a question can have at most {MaxBytes / 1_000_000} MB together.");

        return [.. files.SelectMany(file =>
        {
            var name = string.Join(' ', (file.Name ?? "").Replace("\0", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (name.Length is 0 or > 200) throw new FormatException("A file needs a name of at most 200 characters.");
            var data = file.Data ?? [];
            if (PictureType(data) is { } type) return [new Attachment(name, type, data)];
            try
            {
                var (text, pages) = DocumentReader.ReadWithScans(name, data);
                List<Attachment> read = text.Length > 0 ? [new Attachment(name, null, Encoding.UTF8.GetBytes(text))] : [];
                if (pages is null) return read;

                // The model sees scanned pages as pictures, which is quicker than reading them first.
                var scans = Enumerable.Range(0, pages.Count).Where(i => pages[i] is null).ToList();
                if (scans.Count > MaxPictures)
                    throw new FormatException($"A question can have at most {MaxPictures} scanned pages. An administrator can add longer files under Documents.");
                return [.. read, .. scans.Select(i => new Attachment($"{name}, page {i + 1}", "image/jpeg", PagePictures.Render(data, i)))];
            }
            catch (FormatException ex)
            {
                throw new FormatException($"{name}: {ex.Message}", ex);
            }
        })];
    }

    /// <summary>Recognizes the pictures models accept by their first bytes; a file name can say anything.</summary>
    internal static string? PictureType(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']) ? "image/png"
        : data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : data.StartsWith("GIF8"u8) ? "image/gif"
        : data.Length > 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    /// <summary>
    /// Builds what the model gets to read. Attached text shares one limit, and the newest files come first,
    /// because a model silently forgets the beginning of a conversation that is too long for it.
    /// </summary>
    /// <returns>The messages, and whether a file of the last one had to be cut.</returns>
    public static (List<ChatMessage> Messages, bool Shortened) Combine(
        IReadOnlyList<(string Role, string Text, IReadOnlyList<Attachment> Files)> turns, int maxCharacters)
    {
        var (left, pictures, shortened) = (maxCharacters, MaxPictures, false);
        var messages = new List<ChatMessage>();
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            var (role, text, files) = turns[i];
            List<AIContent> contents = [];
            foreach (var file in files)
            {
                if (file.MediaType is { } type)
                {
                    contents.Add(new TextContent($"[Picture: {file.Name}]" + (pictures > 0 ? "" : " (no longer included)")));
                    if (pictures-- > 0) contents.Add(new DataContent(file.Content, type));
                    continue;
                }
                var full = Encoding.UTF8.GetString(file.Content);
                var part = full.Length <= left ? full : full[..left];
                left -= part.Length;
                if (part.Length < full.Length && i == turns.Count - 1) shortened = true;
                var note = part.Length == full.Length ? "" : part.Length == 0 ? " (does not fit any more)" : " (only the start)";
                contents.Add(new TextContent($"[File: {file.Name}]{note}\n{part}\n[End of file]\n"));
            }
            contents.Add(new TextContent(text));
            messages.Insert(0, new ChatMessage(new ChatRole(role), contents));
        }
        return (messages, shortened);
    }
}
