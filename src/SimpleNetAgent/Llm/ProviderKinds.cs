namespace SimpleNetAgent.Llm;

/// <param name="Endpoint">Fixed or suggested address. Empty when only the administrator can know it.</param>
/// <param name="Path">What the OpenAI-compatible API adds to the address.</param>
public sealed record ProviderKind(string Id, string Label, string Endpoint, string Path, bool NeedsKey);

/// <summary>Every supported service offers an OpenAI-compatible API, so they differ only in address and key.</summary>
public static class ProviderKinds
{
    public static IReadOnlyList<ProviderKind> All { get; } =
    [
        new("openai", "OpenAI", "https://api.openai.com", "v1", true),
        new("azure", "Azure OpenAI", "", "openai/v1", true),
        new("anthropic", "Anthropic", "https://api.anthropic.com", "v1", true),
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com", "v1beta/openai", true),
        new("ollama", "Ollama", "http://host.docker.internal:11434", "v1", false),
        new("compatible", "Other OpenAI-compatible", "", "v1", false),
    ];

    public static ProviderKind? Find(string? id) => All.FirstOrDefault(k => k.Id == id);

    /// <summary>Completes an address, whether or not it was pasted with the API path already on it.</summary>
    public static Uri ToApiAddress(ProviderKind kind, string endpoint)
    {
        var root = endpoint.Trim().TrimEnd('/');
        return new Uri(root.EndsWith("/" + kind.Path, StringComparison.OrdinalIgnoreCase) ? root : $"{root}/{kind.Path}");
    }

    public static bool IsWebAddress(string? endpoint) =>
        Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "";
}
