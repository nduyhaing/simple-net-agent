using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Agents;

/// <summary>Turns a stored agent into a runnable one: instructions, chosen tools, documents and helper agents.</summary>
public sealed class AgentBuilder(Store store, KnowledgeBase knowledge, ChatClients clients, LlmConnection llm)
{
    public async Task<AIAgent> BuildAsync(AgentRecord agent, CurrentUser user, CancellationToken ct)
    {
        var tools = await OwnToolsAsync(agent, ct);
        var position = 0;
        foreach (var helperId in agent.Helpers.Where(id => id != agent.Id).Distinct())
        {
            if (await store.FindAgentAsync(helperId, ct) is not { } helper || !user.CanUse(helper))
                continue;
            // A helper gets its own tools but no helpers, so agents can never call each other in a loop.
            var runnable = await CreateAsync(helper, await OwnToolsAsync(helper, ct), ct);
            tools.Add(runnable.AsAIFunction(new AIFunctionFactoryOptions
            {
                Name = $"ask_helper_{++position}",
                Description = $"Asks the agent \"{helper.Name}\". {helper.Description}",
            }));
        }
        return await CreateAsync(agent, tools, ct);
    }

    private async Task<List<AITool>> OwnToolsAsync(AgentRecord agent, CancellationToken ct)
    {
        List<AITool> tools = [.. agent.Tools.Where(ToolBox.All.ContainsKey).Select(name => ToolBox.All[name])];
        if ((await store.ListDocumentsAsync(agent.Id, llm.EmbeddingModel, ct)).Any(d => d.Searchable))
            tools.Add(ToolBox.SearchDocuments(knowledge, agent.Id));
        return tools;
    }

    private async Task<ChatClientAgent> CreateAsync(AgentRecord agent, List<AITool> tools, CancellationToken ct)
    {
        var instructions = agent.Instructions;
        if (tools.Any(t => t.Name == ToolBox.SearchToolName))
            instructions += "\n\nYou have documents. Call search_documents before answering a question they might cover, "
                + "base the answer on what it returns and name the source document. If it returns nothing relevant, say so.";
        var chatClient = await clients.ForAgentAsync(agent, ct);
        return new ChatClientAgent(chatClient, name: agent.Name, instructions: instructions, description: agent.Description, tools: tools);
    }
}
