using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI;

namespace SimpleNetAgent.Llm;

public static class LlmRegistration
{
    public static void AddLlm(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = (configuration.GetSection("Llm").Get<LlmSettings>() ?? new LlmSettings()).Resolve();
        var client = new OpenAIClient(
            new ApiKeyCredential(connection.ApiKey),
            new OpenAIClientOptions
            {
                Endpoint = connection.Endpoint,
                NetworkTimeout = TimeSpan.FromMinutes(5), // A CPU-only model can take minutes to load and answer.
            });

        services.AddSingleton(connection);
        services.AddSingleton(_ => client.GetEmbeddingClient(connection.EmbeddingModel).AsIEmbeddingGenerator());
        services.AddSingleton<IChatClient>(_ =>
        {
            var chat = client.GetChatClient(connection.ChatModel).AsIChatClient();
            // Small local models spend most of their time "thinking"; skip that so replies stay usable.
            return connection.Provider == "ollama"
                ? chat.AsBuilder().ConfigureOptions(o => o.Reasoning = new() { Effort = ReasoningEffort.None }).Build()
                : chat;
        });
    }
}
