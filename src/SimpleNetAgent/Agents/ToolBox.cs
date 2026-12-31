using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;

namespace SimpleNetAgent.Agents;

/// <summary>Tools an agent can be given. Add a method and list it in <see cref="All"/> to offer a new one.</summary>
public sealed class ToolBox
{
    public const string SearchToolName = "search_documents";

    public ToolBox(WebTools web)
    {
        List<AIFunction> tools =
        [
            AIFunctionFactory.Create(CurrentTime, "current_time"),
            AIFunctionFactory.Create(Calculate, "calculate"),
            AIFunctionFactory.Create(web.WeatherAsync, "weather"),
            AIFunctionFactory.Create(web.ReadPageAsync, "read_web_page"),
        ];
        if (web.CanSearch) tools.Add(AIFunctionFactory.Create(web.SearchAsync, "web_search"));
        All = tools.ToDictionary(tool => tool.Name);
    }

    public IReadOnlyDictionary<string, AIFunction> All { get; }

    [Description("Gets the current date and time.")]
    private static string CurrentTime([Description("IANA time zone, for example Asia/Ho_Chi_Minh. Defaults to UTC.")] string? timeZone = null)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone, out var zone))
            return $"Unknown time zone '{timeZone}'.";
        return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("dddd yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    }

    [Description("Calculates an arithmetic expression. Supports + - * / ^ and parentheses.")]
    private static string Calculate([Description("For example (12.5 + 3) * 4")] string expression)
    {
        try
        {
            return Calculator.Evaluate(expression).ToString(CultureInfo.InvariantCulture);
        }
        catch (FormatException ex)
        {
            return ex.Message; // Lets the model correct itself and try again.
        }
    }

    /// <summary>Tools to open the given skills. The model first sees only their names and descriptions.</summary>
    public static IEnumerable<AIFunction> OpenSkills(Store store, IReadOnlyList<SkillRecord> skills)
    {
        yield return AIFunctionFactory.Create(
            ([Description("Name of the skill")] string name) =>
            {
                if (Find(name) is not { } skill) return Unknown(name);
                var files = skill.Files.Length == 0 ? ""
                    : "\n\nThis skill has more files. When the instructions mention one, open it yourself before you answer:\n"
                        + string.Join('\n', skill.Files.Select(path => $"- read_skill_file(name: \"{skill.Name}\", path: \"{path}\")"));
                return skill.Body + files;
            },
            "load_skill", "Opens a skill and returns its instructions.");

        if (skills.Any(s => s.Files.Length > 0))
            yield return AIFunctionFactory.Create(
                async ([Description("Name of the skill")] string name, [Description("Path of the file, as load_skill lists it")] string path, CancellationToken ct) =>
                    Find(name) is not { } skill ? Unknown(name)
                    : await store.ReadSkillFileAsync(skill.Id, path, ct) ?? $"There is no file '{path}'. Files: {string.Join(", ", skill.Files)}",
                "read_skill_file", "Reads a file that belongs to a skill.");

        SkillRecord? Find(string name) => skills.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        string Unknown(string name) => $"There is no skill called '{name}'. Skills: {string.Join(", ", skills.Select(s => s.Name))}";
    }

    public static AIFunction SearchDocuments(KnowledgeBase knowledge, Guid agentId, bool withFacts) => AIFunctionFactory.Create(
        async ([Description("What to look for, in natural language")] string query, CancellationToken ct) =>
        {
            var passages = await knowledge.SearchAsync(agentId, query, ct);
            var text = string.Join("\n\n", passages.Select(p => $"[{p.Document}]\n{p.Text}"));
            if (!withFacts || await knowledge.SearchFactsAsync(agentId, query, passages, ct) is not { Count: > 0 } facts) return text;
            return text + "\n\nFacts from other parts of the documents that may connect to the question:\n"
                + string.Join('\n', facts.Select(f => $"- {f.Subject} {f.Relation} {f.Object} [{f.Document}]"));
        },
        SearchToolName,
        "Searches the documents uploaded for this agent and returns the most relevant passages.");
}
