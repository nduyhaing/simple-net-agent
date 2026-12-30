using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.AI;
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

    public static AIFunction SearchDocuments(KnowledgeBase knowledge, Guid agentId) => AIFunctionFactory.Create(
        async ([Description("What to look for, in natural language")] string query, CancellationToken ct) =>
        {
            var passages = await knowledge.SearchAsync(agentId, query, ct);
            return string.Join("\n\n", passages.Select(p => $"[{p.Document}]\n{p.Text}"));
        },
        SearchToolName,
        "Searches the documents uploaded for this agent and returns the most relevant passages.");
}
