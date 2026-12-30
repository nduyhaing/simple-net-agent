using SimpleNetAgent.Agents;

namespace SimpleNetAgent.Tests;

public class McpConnectorTests
{
    [Fact]
    public void Only_chosen_tools_of_a_server_are_allowed()
    {
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        string[] entries = [$"{one}/stock.level", $"{one}/a/b"];

        Assert.Equal(["a/b", "stock.level"], McpConnector.ChosenTools(entries, one)!.Order());
        Assert.Null(McpConnector.ChosenTools(entries, two)); // No entry means all tools.
        Assert.Null(McpConnector.ChosenTools(null, one));
    }
}
