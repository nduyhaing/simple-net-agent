namespace SimpleNetAgent.Data;

public sealed record AgentRecord(Guid Id, string Name, string Description, string Instructions, string[] Tools, Guid[] Helpers, string Access, string[] Roles);

public sealed record AgentInput(string? Name, string? Description, string? Instructions, string[]? Tools, Guid[]? Helpers, string? Access, string[]? Roles);

public sealed record ConversationRecord(Guid Id, Guid AgentId, Guid? OwnerId, string Title, DateTime UpdatedAt);

public sealed record MessageRecord(string Role, string Content, DateTime CreatedAt);

/// <param name="Searchable">False when the text was embedded by a model other than the active one.</param>
public sealed record DocumentRecord(Guid Id, string Name, int Chunks, bool Searchable, DateTime CreatedAt);

public sealed record Passage(string Document, string Text, double Score);
