using Microsoft.Extensions.AI;

namespace SimpleNetAgent.Llm;

public static class LlmRegistration
{
    public static void AddLlm(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = (configuration.GetSection("Llm").Get<LlmSettings>() ?? new LlmSettings()).Resolve();
        services.AddSingleton(connection);
        services.AddSingleton<ChatClients>();
        services.AddSingleton(_ => ChatClients.Connect(connection.Endpoint, connection.ApiKey)
            .GetEmbeddingClient(connection.EmbeddingModel).AsIEmbeddingGenerator().AsBuilder().UseOpenTelemetry(sourceName: Monitoring.Models).Build());
    }
}
