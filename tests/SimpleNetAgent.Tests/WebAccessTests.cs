using System.Net;
using SimpleNetAgent.Agents;

namespace SimpleNetAgent.Tests;

public class WebAccessTests
{
    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.17.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("2001:0:7f00:1::", false)]
    public void Only_internet_addresses_are_public(string address, bool expected) =>
        Assert.Equal(expected, PublicNetwork.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task Client_refuses_this_computer()
    {
        using var client = PublicNetwork.CreateClient();
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://localhost:1/"));
        Assert.Contains("not on the public internet", error.ToString());
    }

    [Fact]
    public void Html_becomes_readable_text() =>
        Assert.Equal("Title\nOne & two\nthree", WebTools.ToText(
            "<html><head><title>x</title></head><body><h1>Title</h1><script>alert('<p>no</p>')</script><p>One &amp;\n  <b>two</b></p><!-- no --><p>three</p></body></html>"));

    [Theory]
    [InlineData("<head><title>A &amp; B</title></head><p>Text</p>", "Page title: A & B\nText")]
    [InlineData("<p>Text</p>", "Text")]
    public void Page_text_starts_with_the_title(string html, string expected) => Assert.Equal(expected, WebTools.PageToText(html));

    [Theory]
    [InlineData("search", "mcp2_search")]
    [InlineData("files.read/all", "mcp2_files_read_all")]
    public void Mcp_tool_names_are_safe_for_models(string tool, string expected) => Assert.Equal(expected, McpConnector.ToolName(2, tool));

    [Fact]
    public void Long_mcp_tool_names_are_cut() => Assert.Equal(64, McpConnector.ToolName(1, new string('a', 100)).Length);
}
