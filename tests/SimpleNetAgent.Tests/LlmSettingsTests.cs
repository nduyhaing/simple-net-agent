using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Tests;

public class LlmSettingsTests
{
    [Theory]
    [InlineData("http://localhost:11434")]
    [InlineData("http://localhost:11434/")]
    [InlineData("http://localhost:11434/v1")]
    public void Ollama_uses_the_v1_endpoint(string baseUrl)
    {
        var connection = new LlmSettings { Provider = "Ollama", Ollama = new() { BaseUrl = baseUrl, ChatModel = "c", EmbeddingModel = "e" } }.Resolve();

        Assert.Equal("http://localhost:11434/v1", connection.Endpoint.ToString());
        Assert.Equal(("c", "e"), (connection.ChatModel, connection.EmbeddingModel));
    }

    [Theory]
    [InlineData("https://demo.openai.azure.com/")]
    [InlineData("https://demo.openai.azure.com/openai/v1/")]
    public void Azure_uses_the_v1_endpoint_and_key(string endpoint)
    {
        var connection = new LlmSettings { Provider = "azure", Azure = Azure(endpoint, "secret") }.Resolve();

        Assert.Equal("https://demo.openai.azure.com/openai/v1", connection.Endpoint.ToString());
        Assert.Equal("secret", connection.ApiKey);
    }

    [Fact]
    public void Missing_azure_key_is_named_in_the_error()
    {
        var settings = new LlmSettings { Provider = "azure", Azure = Azure("https://demo.openai.azure.com", "") };

        Assert.Contains("Llm:Azure:ApiKey", Assert.Throws<InvalidOperationException>(() => settings.Resolve()).Message);
    }

    [Fact]
    public void Unknown_provider_is_rejected() =>
        Assert.Throws<InvalidOperationException>(() => new LlmSettings { Provider = "other" }.Resolve());

    private static LlmSettings.AzureSettings Azure(string endpoint, string key) =>
        new() { Endpoint = endpoint, ApiKey = key, ChatDeployment = "chat", EmbeddingDeployment = "embed" };
}
