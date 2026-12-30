using System.IO.Compression;
using System.Text;
using SimpleNetAgent.Agents;

namespace SimpleNetAgent.Tests;

public class SkillPackageTests
{
    private const string Skill = "---\nname: refunds\ndescription: \"How to: refund\"\n---\n\n# Refunds\nAsk first.\n";

    [Fact]
    public void Reads_a_single_file()
    {
        var skill = SkillPackage.Read(Encoding.UTF8.GetBytes(Skill.Replace("\n", "\r\n")));
        Assert.Equal(("refunds", "How to: refund", "# Refunds\nAsk first."), (skill.Name, skill.Description, skill.Body));
        Assert.Empty(skill.Files);
    }

    [Fact]
    public void Reads_a_description_over_several_lines()
    {
        var skill = SkillPackage.Read(Encoding.UTF8.GetBytes("---\ndescription: >-\n  One\n  two\nname: x\n---\nBody"));
        Assert.Equal("One two", skill.Description);
    }

    [Fact]
    public void Reads_text_files_next_to_the_skill_and_nothing_else()
    {
        var skill = SkillPackage.Read(Zip(("pack/SKILL.md", Text(Skill)), ("pack/docs/rates.md", Text("5%")), ("pack/logo.png", [0x89, 0xFF, 0]), ("other.md", Text("no"))));
        Assert.Equal(new Dictionary<string, string> { ["docs/rates.md"] = "5%" }, skill.Files);
    }

    public static TheoryData<string, byte[]> Unusable => new()
    {
        { "no header", Text("# Just text") },
        { "open header", Text("---\nname: x\n") },
        { "no description", Text("---\nname: x\n---\n") },
        { "binary", [0x89, 0xFF, 0] },
        { "empty", [] },
        { "damaged zip", "PK broken"u8.ToArray() },
        { "no SKILL.md", Zip(("readme.md", Text("x"))) },
        { "unpacks too large", Zip(("SKILL.md", Text(Skill)), ("a.txt", new byte[50_000_000])) },
        { "too many files", Zip([.. Enumerable.Range(0, 101).Select(i => ($"{i}.md", Text("x"))), ("SKILL.md", Text(Skill))]) },
    };

    [Theory]
    [MemberData(nameof(Unusable), DisableDiscoveryEnumeration = true)]
    public void Explains_what_is_wrong(string problem, byte[] content)
    {
        Assert.NotEmpty(problem);
        Assert.NotEmpty(Assert.Throws<FormatException>(() => SkillPackage.Read(content)).Message);
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Zip(params (string Path, byte[] Content)[] files)
    {
        using var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create))
            foreach (var (path, content) in files)
            {
                using var stream = archive.CreateEntry(path).Open();
                stream.Write(content);
            }
        return result.ToArray();
    }

    [Fact]
    public void An_exported_skill_can_be_added_again()
    {
        var skill = new SkillPackage("Refunds: \"fast\"", "'Quoted' # and: more", "# Steps\n\n---\nDone.",
            new Dictionary<string, string> { ["notes/a.txt"] = "A", ["../../evil.txt"] = "B" });

        var again = SkillPackage.Read(skill.ToZip());

        Assert.Equal((skill.Name, skill.Description, skill.Body), (again.Name, again.Description, again.Body));
        Assert.Equal(["notes/a.txt"], again.Files.Keys);
    }
}
