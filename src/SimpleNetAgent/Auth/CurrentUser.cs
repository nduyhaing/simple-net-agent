using System.Security.Claims;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Auth;

/// <summary>Who is asking, and which agents they may use.</summary>
public sealed record CurrentUser(Guid Id, string Name, bool IsAdmin, string[] Roles)
{
    public const string AdminPolicy = "admin";
    private const string AdminClaim = "admin";
    private const string StampClaim = "stamp";

    /// <summary>Anyone without an account.</summary>
    public static CurrentUser Guest { get; } = new(Guid.Empty, "Guest", false, []);

    public bool IsGuest => Id == Guid.Empty;

    public bool CanUse(AgentRecord agent) => IsAdmin || agent.Published && agent.Access switch
    {
        AgentAccess.Public => true,
        AgentAccess.Members => !IsGuest,
        AgentAccess.Roles => agent.Roles.Intersect(Roles, StringComparer.OrdinalIgnoreCase).Any(),
        _ => false,
    };

    public static ClaimsPrincipal ToPrincipal(UserRecord user)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Name),
            new(StampClaim, user.Stamp.ToString()),
            .. user.Roles.Select(role => new Claim(ClaimTypes.Role, role)),
        ];
        if (user.IsAdmin) claims.Add(new Claim(AdminClaim, "true"));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "cookie"));
    }

    public static CurrentUser? From(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? new CurrentUser(id, principal.Identity?.Name ?? "", IsAdministrator(principal),
                [.. principal.FindAll(ClaimTypes.Role).Select(c => c.Value)])
            : null;

    public static bool IsAdministrator(ClaimsPrincipal principal) => principal.HasClaim(AdminClaim, "true");

    public static bool HasStamp(ClaimsPrincipal principal, Guid stamp) => principal.HasClaim(StampClaim, stamp.ToString());

    /// <summary>Lets endpoints take a <see cref="CurrentUser"/> parameter. Those endpoints must require sign-in.</summary>
    public static ValueTask<CurrentUser?> BindAsync(HttpContext http) => ValueTask.FromResult(From(http.User));
}

public static class AgentAccess
{
    /// <summary>Every signed-in user.</summary>
    public const string Members = "members";
    /// <summary>Users holding at least one of the agent's roles.</summary>
    public const string Roles = "roles";

    /// <summary>Everybody, also without an account.</summary>
    public const string Public = "public";

    public static bool IsValid(string access) => access is Members or Roles or Public;
}
