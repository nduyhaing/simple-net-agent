using System.Text;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Agents;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Tests;

public class AttachmentsTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 1];

    private static Attachment Text(string name, string text) => new(name, null, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Pictures_are_recognized_by_content_and_the_rest_becomes_text()
    {
        var files = Attachments.Read([new("a.txt", Png), new("b.md", "Hello"u8.ToArray())]);
        Assert.Equal(["image/png", null], files.Select(f => f.MediaType));
        Assert.Equal("Hello", Encoding.UTF8.GetString(files[1].Content));
    }

    [Fact]
    public void Unusable_files_are_refused_by_name()
    {
        Assert.StartsWith("x.bin: ", Assert.Throws<FormatException>(() => Attachments.Read([new("x.bin", [0, 0xFF])])).Message);
        Assert.Throws<FormatException>(() => Attachments.Read([new(" ", Png)]));
        Assert.Throws<FormatException>(() => Attachments.Read([new("empty.txt", null)]));
        Assert.Throws<FormatException>(() => Attachments.Read([.. Enumerable.Repeat(new Attachments.Input("a.png", Png), 6)]));
        Assert.Throws<FormatException>(() => Attachments.Read([new("big.txt", new byte[Attachments.MaxBytes + 1])]));
    }

    [Fact]
    public void The_newest_files_get_the_space()
    {
        var (messages, shortened) = Attachments.Combine(
        [
            ("user", "first", [Text("old.txt", "0123456789")]),
            ("assistant", "ok", []),
            ("user", "second", [Text("new.txt", "abcdefgh")]),
        ], maxCharacters: 12);

        Assert.False(shortened);
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => m.Role.Value));
        Assert.Contains("(only the start)\n0123\n", messages[0].Text);
        Assert.Contains("[File: new.txt]\nabcdefgh\n", messages[2].Text);
        Assert.EndsWith("second", messages[2].Text);
    }

    [Fact]
    public void Cutting_a_new_file_is_reported() =>
        Assert.True(Attachments.Combine([("user", "q", [Text("a.txt", "abcdef")])], maxCharacters: 3).Shortened);

    [Fact]
    public void Only_the_newest_pictures_are_sent()
    {
        var turns = Enumerable.Range(0, 6).Select(i => ("user", $"q{i}", (IReadOnlyList<Attachment>)[new Attachment("p.png", "image/png", Png)])).ToList();
        var (messages, _) = Attachments.Combine(turns, 100);
        Assert.Equal([false, false, true, true, true, true], messages.Select(m => m.Contents.OfType<DataContent>().Any()));
    }
}
