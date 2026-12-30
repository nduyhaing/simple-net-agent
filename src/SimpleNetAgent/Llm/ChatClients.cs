using System.ClientModel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.AI;
using OpenAI;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Llm;

/// <summary>Finds the model an agent talks to: its own provider, or the default one from the settings.</summary>
public sealed class ChatClients(Store store, LlmConnection fallback, IDataProtectionProvider protection)
{
    private const string NoKey = "not-needed"; // The client refuses an empty key, even for servers that ignore it.

    private readonly IDataProtector _protector = protection.CreateProtector("provider-keys");

    public string Protect(string key) => _protector.Protect(key);

    public async Task<IChatClient> ForAgentAsync(AgentRecord agent, UsageMeter meter, CancellationToken ct)
    {
        if (agent.ProviderId is not { } id)
            return Build(Connect(fallback.Endpoint, fallback.ApiKey), fallback.ChatModel, fallback.Provider == "ollama", agent.Temperature, meter);

        var provider = await store.FindProviderAsync(id, ct) ?? throw new InvalidOperationException($"Provider {id} no longer exists.");
        return Build(Connect(provider), agent.Model ?? provider.Models[0], provider.Kind == "ollama", agent.Temperature, meter);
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

    private static IChatClient Build(OpenAIClient client, string model, bool isOllama, float? temperature, UsageMeter meter) =>
        meter.Watch(client.GetChatClient(model).AsIChatClient(), model).AsBuilder().ConfigureOptions(options =>
        {
            options.Temperature = temperature;
            // Small local models spend most of their time "thinking"; skip that so replies stay usable.
            if (isOllama) options.Reasoning = new() { Effort = ReasoningEffort.None };
        }).Build();
}
