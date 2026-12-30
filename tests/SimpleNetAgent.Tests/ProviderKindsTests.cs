using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Tests;

public class ProviderKindsTests
{
    [Theory]
    [InlineData("openai", "https://api.openai.com", "https://api.openai.com/v1")]
    [InlineData("openai", "https://api.openai.com/v1/", "https://api.openai.com/v1")]
    [InlineData("azure", "https://demo.openai.azure.com/", "https://demo.openai.azure.com/openai/v1")]
    [InlineData("gemini", "https://generativelanguage.googleapis.com", "https://generativelanguage.googleapis.com/v1beta/openai")]
    public void Address_gets_the_api_path_once(string kind, string endpoint, string expected) =>
        Assert.Equal(expected, ProviderKinds.ToApiAddress(ProviderKinds.Find(kind)!, endpoint).ToString());

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://localhost:11434", true)]
    [InlineData("example.com", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("https://user:pw@example.com", false)]
    [InlineData("https://example.com?x=1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_web_addresses_are_accepted(string? endpoint, bool expected) =>
        Assert.Equal(expected, ProviderKinds.IsWebAddress(endpoint));
}
