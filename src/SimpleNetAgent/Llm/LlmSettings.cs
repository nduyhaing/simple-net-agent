namespace SimpleNetAgent.Llm;

public sealed class LlmSettings
{
    public string Provider { get; set; } = "ollama";
    public OllamaSettings Ollama { get; set; } = new();
    public AzureSettings Azure { get; set; } = new();

    public sealed class OllamaSettings
    {
        public string BaseUrl { get; set; } = "";
        public string ChatModel { get; set; } = "";
        public string EmbeddingModel { get; set; } = "";
    }

    public sealed class AzureSettings
    {
        public string Endpoint { get; set; } = "";
        public string ApiKey { get; set; } = "";
        public string ChatDeployment { get; set; } = "";
        public string EmbeddingDeployment { get; set; } = "";
    }

    /// <summary>
    /// Ollama and Azure OpenAI both speak the OpenAI protocol, so choosing a provider only
    /// means choosing an address, a key and two model names.
    /// </summary>
    public LlmConnection Resolve() => Provider.Trim().ToLowerInvariant() switch
    {
        "ollama" => new LlmConnection(
            "ollama",
            Join(Required(Ollama.BaseUrl, "Llm:Ollama:BaseUrl"), "v1"),
            "not-needed", // Ollama ignores the key, but the client refuses an empty one.
            Required(Ollama.ChatModel, "Llm:Ollama:ChatModel"),
            Required(Ollama.EmbeddingModel, "Llm:Ollama:EmbeddingModel")),
        "azure" => new LlmConnection(
            "azure",
            Join(Required(Azure.Endpoint, "Llm:Azure:Endpoint"), "openai/v1"),
            Required(Azure.ApiKey, "Llm:Azure:ApiKey"),
            Required(Azure.ChatDeployment, "Llm:Azure:ChatDeployment"),
            Required(Azure.EmbeddingDeployment, "Llm:Azure:EmbeddingDeployment")),
        var other => throw new InvalidOperationException($"Llm:Provider is '{other}'. Use 'ollama' or 'azure'."),
    };

    private static string Required(string value, string key) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"{key} is not set.") : value.Trim();

    private static Uri Join(string address, string path)
    {
        var root = address.TrimEnd('/');
        return new Uri(root.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase) ? root : $"{root}/{path}");
    }
}

public sealed record LlmConnection(string Provider, Uri Endpoint, string ApiKey, string ChatModel, string EmbeddingModel);
