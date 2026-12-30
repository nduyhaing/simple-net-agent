using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Tests;

public class AccessTests
{
    [Theory]
    [InlineData("members", "", false, true)]
    [InlineData("roles", "hr", false, true)]
    [InlineData("roles", "HR", false, true)]
    [InlineData("roles", "finance", false, false)]
    [InlineData("roles", "", false, false)]
    [InlineData("roles", "", true, true)]
    [InlineData("something-else", "hr", false, false)]
    public void Access_follows_the_agent_settings(string access, string role, bool isAdmin, bool expected)
    {
        var agent = new AgentRecord(Guid.NewGuid(), "a", "", "", [], [], access, ["hr"]);
        var user = new CurrentUser(Guid.NewGuid(), "u", isAdmin, role == "" ? [] : [role]);

        Assert.Equal(expected, user.CanUse(agent));
    }

    [Fact]
    public void Drafts_are_for_administrators()
    {
        var draft = new AgentRecord(Guid.NewGuid(), "a", "", "", [], [], AgentAccess.Public, [], Published: false);

        Assert.False(CurrentUser.Guest.CanUse(draft));
        Assert.False(new CurrentUser(Guid.NewGuid(), "u", false, []).CanUse(draft));
        Assert.True(new CurrentUser(Guid.NewGuid(), "a", true, []).CanUse(draft));
    }

    [Theory]
    [InlineData("public", true)]
    [InlineData("members", false)]
    [InlineData("roles", false)]
    public void Guests_only_get_public_agents(string access, bool expected) =>
        Assert.Equal(expected, CurrentUser.Guest.CanUse(new AgentRecord(Guid.NewGuid(), "a", "", "", [], [], access, [])));

    [Fact]
    public void A_user_survives_the_trip_through_the_cookie()
    {
        var record = new UserRecord(Guid.NewGuid(), "Lan", "hash", true, ["hr", "it"], false, Guid.NewGuid(), DateTime.UtcNow);
        var principal = CurrentUser.ToPrincipal(record);
        var user = CurrentUser.From(principal)!;

        Assert.Equal((record.Id, "Lan", true), (user.Id, user.Name, user.IsAdmin));
        Assert.Equal(record.Roles, user.Roles);
        Assert.True(CurrentUser.HasStamp(principal, record.Stamp));
        Assert.False(CurrentUser.HasStamp(principal, Guid.NewGuid()));
        Assert.DoesNotContain(principal.Claims, c => c.Value == "hash");
    }
}
