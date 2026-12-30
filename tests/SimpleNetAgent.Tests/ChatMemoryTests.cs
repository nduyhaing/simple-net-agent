using SimpleNetAgent.Agents;

namespace SimpleNetAgent.Tests;

public class ChatMemoryTests
{
    [Theory]
    [InlineData(new int[0], 0)]
    [InlineData(new[] { 100, 100, 100, 100 }, 0)]          // Fits.
    [InlineData(new[] { 900, 900 }, 0)]                    // Too long, but the last pair always stays.
    [InlineData(new[] { 100, 300, 100, 300, 100, 200 }, 4)] // Only the last pair fits into half the room.
    [InlineData(new[] { 400, 400, 50, 50, 50, 50 }, 0)]    // Exactly the limit.
    [InlineData(new[] { 400, 500, 50, 50, 50, 50 }, 2)]
    [InlineData(new[] { 100, 100, 900, 900 }, 2)]
    public void Older_messages_are_summarized_once_a_chat_is_too_long(int[] lengths, int expected) =>
        Assert.Equal(expected, ChatMemory.CountOlder(lengths, limit: 1000));

    [Fact]
    public void Many_short_messages_are_summarized_too() =>
        Assert.Equal(22, ChatMemory.CountOlder([.. Enumerable.Repeat(1, 42)], limit: 1000));
}
