using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Agents;

/// <summary>An agent ready to answer, with the MCP connections its tools need. Dispose it after the reply.</summary>
public sealed class RunnableAgent : IAsyncDisposable
{
    internal List<McpClient> Connections { get; } = [];
    public List<string> Warnings { get; } = [];
    public AIAgent Agent { get; internal set; } = null!;

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in Connections)
            await connection.DisposeAsync();
    }
}

/// <summary>Turns a stored agent into a runnable one: instructions, chosen tools, documents and helper agents.</summary>
public sealed class AgentBuilder(
    Store store, KnowledgeBase knowledge, ChatClients clients, LlmConnection llm, ToolBox toolBox, McpConnector mcp, ILogger<AgentBuilder> log)
{
    // Short on purpose: small models follow an example better than a description.
    private const string CardInstructions = """


        You can show cards and forms. Write them as a code block of JSON in exactly this shape.

        To present one or more things with their details, such as products, places or a weather report:
        ```cards
        {"cards": [{"title": "Room 12", "subtitle": "First floor", "facts": [{"label": "Seats", "value": "8"}], "buttons": ["Book room 12"]}]}
        ```
        "buttons" are optional. The user can press one to send its text to you.

        To ask the user for several details at once:
        ```form
        {"title": "Book a room", "fields": [{"label": "Date", "type": "date", "required": true}, {"label": "Size", "options": ["Small", "Large"]}, {"label": "Notes", "type": "long"}], "button": "Book"}
        ```
        The types are text, long, number, date and yesno. The user's entries come back to you as the next message.
        Then work with them and answer in text; do not show the same form again.

        Start the block with ```cards or ```form as above, never with ```json.
        Use them only where they help, with real values instead of the ones above, and never ask for passwords.
        Answer everything else as normal text.
        """;

    public async Task<RunnableAgent> BuildAsync(AgentRecord agent, CurrentUser user, UsageMeter meter, CancellationToken ct)
    {
        var result = new RunnableAgent();
        try
        {
            var tools = await OwnToolsAsync(agent, result, ct);
            var position = 0;
            foreach (var helperId in agent.Helpers.Where(id => id != agent.Id).Distinct())
            {
                if (await store.FindAgentAsync(helperId, ct) is not { } helper || !user.CanUse(helper))
                    continue;
                // A helper gets its own tools but no helpers, so agents can never call each other in a loop.
                var runnable = await CreateAsync(helper, await OwnToolsAsync(helper, result, ct), meter, ct);
                tools.Add(runnable.AsAIFunction(new AIFunctionFactoryOptions
                {
                    Name = $"ask_helper_{++position}",
                    Description = $"Asks the agent \"{helper.Name}\". {helper.Description}",
                }));
            }
            if (agent.Cards) agent = agent with { Instructions = agent.Instructions + CardInstructions };
            var preferences = await store.GetPreferencesAsync(user.Id, ct);
            result.Agent = await CreateAsync(preferences.Length == 0 ? agent : agent with
            {
                Instructions = $"{agent.Instructions}\n\nThe user asks you to keep this in mind, as far as it fits the instructions above:\n{preferences}",
            }, tools, meter, ct);
            return result;
        }
        catch
        {
            await result.DisposeAsync();
            throw;
        }
    }

    private async Task<List<AITool>> OwnToolsAsync(AgentRecord agent, RunnableAgent result, CancellationToken ct)
    {
        List<AITool> tools = [.. agent.Tools.Where(toolBox.All.ContainsKey).Select(name => toolBox.All[name])];
        if ((await store.ListDocumentsAsync(agent.Id, llm.EmbeddingModel, ct)).Any(d => d.Searchable))
            tools.Add(ToolBox.SearchDocuments(knowledge, agent.Id, agent.Graph));

        if (await SkillsOfAsync(agent, ct) is { Count: > 0 } skills)
            tools.AddRange(ToolBox.OpenSkills(store, skills));

        var position = 0;
        foreach (var serverId in agent.McpServers ?? [])
        {
            position++;
            if (await store.FindMcpServerAsync(serverId, ct) is not { } server) continue;
            try
            {
                var (client, offered) = await mcp.ConnectAsync(server, ct);
                result.Connections.Add(client);
                var chosen = McpConnector.ChosenTools(agent.McpTools, serverId);
                tools.AddRange(offered.Where(tool => chosen?.Contains(tool.Name) ?? true).Select(tool => tool.WithName(McpConnector.ToolName(position, tool.Name))).DistinctBy(tool => tool.Name));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One broken server should not take the whole agent down.
                log.LogWarning(ex, "Connecting to MCP server {ServerId} failed", serverId);
                result.Warnings.Add($"The MCP server \"{server.Name}\" could not be used, so its tools are missing from this reply.");
            }
        }
        return tools;
    }

    private async Task<List<SkillRecord>> SkillsOfAsync(AgentRecord agent, CancellationToken ct) =>
        agent.Skills is { Length: > 0 } chosen ? [.. (await store.ListSkillsAsync(ct)).Where(s => chosen.Contains(s.Id))] : [];

    private async Task<ChatClientAgent> CreateAsync(AgentRecord agent, List<AITool> tools, UsageMeter meter, CancellationToken ct)
    {
        var instructions = agent.Instructions;
        if (tools.Any(t => t.Name == ToolBox.SearchToolName))
            instructions += "\n\nYou have documents. Call search_documents before answering a question they might cover, "
                + "base the answer on what it returns and name the source document. If it returns nothing relevant, say so. "
                + "Files and pictures attached to a message are not among them: read those directly.";
        if (await SkillsOfAsync(agent, ct) is { Count: > 0 } skills)
            instructions += "\n\nYou have skills, which are instructions for certain tasks. When a request fits one, call load_skill "
                + "with its name first and follow what it says.\n" + string.Join('\n', skills.Select(s => $"- {s.Name}: {s.Description}"));
        var chatClient = await clients.ForAgentAsync(agent, meter, ct);
        return new ChatClientAgent(chatClient, name: agent.Name, instructions: instructions, description: agent.Description, tools: tools);
    }
}
