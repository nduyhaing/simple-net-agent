using System.ClientModel.Primitives;
using OpenAI.Chat;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Tests;

public class ReasoningReaderTests
{
    [Theory]
    [InlineData("""{"content":"","reasoning":"Let me see"}""", "Let me see")]
    [InlineData("""{"content":"Hello"}""", null)]
    public void Thoughts_are_read_from_the_raw_reply(string delta, string? expected)
    {
        var json = $$"""{"id":"1","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"delta":{{delta}},"finish_reason":null}]}""";
        var update = ModelReaderWriter.Read<StreamingChatCompletionUpdate>(BinaryData.FromString(json))!;
        Assert.Equal(expected, ReasoningReader.Read(update));
    }
}
