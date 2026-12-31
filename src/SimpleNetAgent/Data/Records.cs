namespace SimpleNetAgent.Data;

/// <param name="ProviderId">Null uses the default provider and model from the settings.</param>
/// <param name="Published">False for a draft, which only administrators can use.</param>
/// <param name="McpTools">Entries of the form "server id/tool". A server without any entry gives the agent all its tools.</param>
/// <param name="Cards">Lets the agent put cards and forms into its answers.</param>
/// <param name="Graph">Lets a model look for connections between things in the documents, which search then uses too.</param>
/// <param name="MaxTokens">The longest answer, thoughts included. Null leaves it to the model.</param>
public sealed record AgentRecord(
    Guid Id, string Name, string Description, string Instructions, string[] Tools, Guid[] Helpers, string Access, string[] Roles,
    Guid? ProviderId = null, string? Model = null, float? Temperature = null, Guid[]? McpServers = null, Guid[]? Skills = null, bool Thinking = false, int? MaxTokens = null, bool Published = true, string[]? McpTools = null,
    bool Cards = false, bool Graph = false);

public sealed record AgentInput(
    string? Name, string? Description, string? Instructions, string[]? Tools, Guid[]? Helpers, string? Access, string[]? Roles,
    Guid? ProviderId, string? Model, float? Temperature, Guid[]? McpServers, Guid[]? Skills, bool? Thinking, int? MaxTokens, bool? Published, string[]? McpTools, bool? Cards, bool? Graph);

public sealed record ConversationRecord(Guid Id, Guid AgentId, Guid? OwnerId, string Title, DateTime UpdatedAt);

/// <param name="Searchable">False when the text was embedded by a model other than the active one.</param>
/// <param name="HasFile">False for documents from before the app kept the original files.</param>
/// <param name="State">One of <see cref="ScanState"/>.</param>
/// <param name="Problem">For people, when the state is failed.</param>
public sealed record DocumentRecord(
    Guid Id, string Folder, string Name, int Chunks, bool Searchable, DateTime CreatedAt, bool HasFile, string State, string Problem, int UnreadPages);

/// <summary>Where a document stands whose pages are pictures that a model has to read. Others are always ready.</summary>
public static class ScanState
{
    public const string Ready = "ready";
    public const string Reading = "reading";
    public const string Failed = "failed";
}

public sealed record ScanRecord(Guid DocumentId, Guid AgentId, Guid UserId);

public sealed record Passage(string Document, string Text, double Score, Guid DocumentId, int Position);
