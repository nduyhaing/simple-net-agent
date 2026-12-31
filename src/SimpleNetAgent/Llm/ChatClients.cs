using System.ClientModel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.AI;
using OpenAI;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Llm;

/// <summary>Finds the model an agent talks to: its own provider, or the default one from the settings.</summary>
public sealed class ChatClients(Store store, LlmConnection fallback, IDataProtectionProvider protection, IConfiguration configuration)
{
    private const string NoKey = "not-needed"; // The client refuses an empty key, even for servers that ignore it.

    private readonly IDataProtector _protector = protection.CreateProtector("provider-keys");

    public string Protect(string key) => _protector.Protect(key);

    /// <summary>
    /// How much attached text an agent's model gets. Ollama loads models with a small context by default and drops
    /// what does not fit without an error, so it gets much less than hosted models.
    /// </summary>
    public async Task<int> AttachedCharactersAsync(AgentRecord agent, CancellationToken ct) =>
        await UsesOllamaAsync(agent, ct) ? configuration.GetValue("Llm:Ollama:AttachedCharacters", 8_000) : 100_000;

    /// <summary>The agent with settings for exact work. Some hosted models refuse any temperature but their own, so only Ollama gets one.</summary>
    public async Task<AgentRecord> PreciseAsync(AgentRecord agent, int maxTokens, CancellationToken ct) =>
        agent with { Temperature = await UsesOllamaAsync(agent, ct) ? 0 : null, Thinking = false, MaxTokens = maxTokens };

    private async Task<bool> UsesOllamaAsync(AgentRecord agent, CancellationToken ct) =>
        (agent.ProviderId is { } id ? (await store.FindProviderAsync(id, ct))?.Kind : fallback.Provider) == "ollama";

    /// <summary>How long a chat may get before its older part is summarized.</summary>
    public async Task<int> ChatCharactersAsync(AgentRecord agent, CancellationToken ct) => await AttachedCharactersAsync(agent, ct) / 2;

    public async Task<IChatClient> ForAgentAsync(AgentRecord agent, UsageMeter meter, CancellationToken ct)
    {
        if (agent.ProviderId is not { } id)
            return Build(Connect(fallback.Endpoint, fallback.ApiKey), fallback.ChatModel, fallback.Provider == "ollama", agent, meter);

        var provider = await store.FindProviderAsync(id, ct) ?? throw new InvalidOperationException($"Provider {id} no longer exists.");
        return Build(Connect(provider), agent.Model ?? provider.Models[0], provider.Kind == "ollama", agent, meter);
    }

    public async Task<string[]> ListModelsAsync(ProviderRecord provider, CancellationToken ct)
    {
        var models = await Connect(provider).GetOpenAIModelClient().GetModelsAsync(ct);
        return [.. models.Value.Select(m => m.Id).Order(StringComparer.OrdinalIgnoreCase)];
    }

    private OpenAIClient Connect(ProviderRecord provider)
    {
        var kind = ProviderKinds.Find(provider.Kind) ?? throw new InvalidOperationException($"Unknown provider kind '{provider.Kind}'.");
        var key = provider.ProtectedKey is null ? NoKey : _protector.Unprotect(provider.ProtectedKey);
        return Connect(ProviderKinds.ToApiAddress(kind, provider.Endpoint), key);
    }

    public static OpenAIClient Connect(Uri address, string key) => new(
        new ApiKeyCredential(key),
        new OpenAIClientOptions
        {
            Endpoint = address,
            NetworkTimeout = TimeSpan.FromMinutes(5), // A CPU-only model can take minutes to load and answer.
        });

    private static IChatClient Build(OpenAIClient client, string model, bool isOllama, AgentRecord agent, UsageMeter meter) =>
        meter.Watch(new ReasoningReader(client.GetChatClient(model).AsIChatClient()), model).AsBuilder().ConfigureOptions(options =>
        {
            options.Temperature = agent.Temperature;
            options.MaxOutputTokens = agent.MaxTokens;
            if (agent.Thinking) options.Reasoning = new() { Effort = ReasoningEffort.Medium };
            // Models in Ollama think unless told not to. Other services refuse the setting for models that cannot think.
            else if (isOllama) options.Reasoning = new() { Effort = ReasoningEffort.None };
        }).UseOpenTelemetry(sourceName: Monitoring.Models).Build();
}
