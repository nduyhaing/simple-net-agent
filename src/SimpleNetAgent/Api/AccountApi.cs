using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Api;

public static class AccountApi
{
    private const int MinPasswordLength = 10;
    private const int MaxPasswordLength = 200;

    public sealed record Credentials(string? Name, string? Password, string? Code = null);
    public sealed record TwoFactorInput(string? Password, string? Ticket, string? Code);
    public sealed record SettingsInput(string? SignUp);
    public sealed record PasswordChange(string? Current, string? New);
    public sealed record UserInput(string? Name, string? Password, bool IsAdmin, string[]? Roles, bool Disabled, bool ResetTwoFactor = false);

    /// <param name="Name">The role to change, or null for a new one.</param>
    public sealed record RoleInput(string? Name, string? NewName, Guid[]? Users);

    public static void MapAccountApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/session", async (HttpContext http, Store store, CancellationToken ct) =>
        {
            var user = CurrentUser.From(http.User);
            var needsSetup = user is null && !await store.HasUsersAsync(ct);
            return new { NeedsSetup = needsSetup, CanSignUp = user is null && !needsSetup && await store.GetSignUpAsync(ct) != SignUp.Closed, User = user };
        });

        app.MapPost("/api/setup", async (Credentials input, HttpContext http, Store store, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (Problem(input.Name, input.Password) is { } problem) return problem;
            var user = NewUser(input.Name!, hasher.HashPassword("", input.Password!), isAdmin: true, []);
            if (!await store.CreateFirstAdminAsync(user, ct))
                return Results.Problem("Setup is already done. Sign in instead.", statusCode: 409);
            await http.SignInAsync(CurrentUser.ToPrincipal(user));
            return Results.NoContent();
        }).RequireRateLimiting(AuthRegistration.SignInLimit);

        app.MapPost("/api/sign-up", async (Credentials input, HttpContext http, Store store, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            var mode = await store.GetSignUpAsync(ct);
            // The first account is the administrator's, which only the setup creates.
            if (mode == SignUp.Closed || !await store.HasUsersAsync(ct))
                return Results.Problem("Ask an administrator for an account.", statusCode: 403);
            if (Problem(input.Name, input.Password) is { } problem) return problem;
            var waits = mode != SignUp.Open;
            var user = NewUser(input.Name!, hasher.HashPassword("", input.Password!), isAdmin: false, []) with { Disabled = waits, Pending = waits };
            if (!await store.SaveUserAsync(user, ct)) return NameTaken();
            if (!waits) await http.SignInAsync(CurrentUser.ToPrincipal(user));
            return Results.Ok(new { Waits = waits });
        }).RequireRateLimiting(AuthRegistration.SignUpLimit);

        app.MapPost("/api/login", async (Credentials input, HttpContext http, Store store, TwoFactor twoFactor, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            var user = await store.FindUserByNameAsync(input.Name?.Trim() ?? "", ct);
            // Hash even for unknown names, so the response time does not reveal which names exist.
            var hash = user?.PasswordHash ?? UnknownUserHash.Value;
            var matches = input.Password is { Length: > 0 and <= MaxPasswordLength }
                && hasher.VerifyHashedPassword("", hash, input.Password) != PasswordVerificationResult.Failed;
            if (user is { Pending: true } && matches)
                return Results.Problem("An administrator has to approve your account first.", statusCode: 400);
            if (user is null || !matches || user.Disabled)
                return Results.Problem("The name or password is wrong.", statusCode: 400);
            if (user.TwoFactorSecret is not null && await twoFactor.ProblemAsync(user, input.Code, ct) is { } wrong)
                return Results.Problem(wrong, statusCode: 400, extensions: new Dictionary<string, object?> { ["needsCode"] = true });
            await http.SignInAsync(CurrentUser.ToPrincipal(user));
            return Results.NoContent();
        }).RequireRateLimiting(AuthRegistration.SignInLimit);

        app.MapPost("/api/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.NoContent();
        });

        app.MapPost("/api/password", async (PasswordChange input, CurrentUser me, HttpContext http, Store store, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (await store.FindUserAsync(me.Id, ct) is not { } user) return Results.NotFound();
            if (!Matches(hasher, user, input.Current))
                return Results.Problem("The current password is wrong.", statusCode: 400);
            if (Problem(user.Name, input.New) is { } problem) return problem;
            user = user with { PasswordHash = hasher.HashPassword("", input.New!), Stamp = Guid.NewGuid() };
            await store.SaveUserAsync(user, ct);
            await http.SignInAsync(CurrentUser.ToPrincipal(user));
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting(AuthRegistration.SignInLimit);

        // Deletes the chats, ratings and links of this person as well. Token counts stay, without the name.
        app.MapPost("/api/account/delete", async (TwoFactorInput input, CurrentUser me, HttpContext http, Store store, TwoFactor twoFactor, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (await store.FindUserAsync(me.Id, ct) is not { } user) return Results.NotFound();
            if (!Matches(hasher, user, input.Password)) return Results.Problem("The password is wrong.", statusCode: 400);
            if (user.TwoFactorSecret is not null && await twoFactor.ProblemAsync(user, input.Code, ct) is { } wrong)
                return Results.Problem(wrong, statusCode: 400, extensions: new Dictionary<string, object?> { ["needsCode"] = true });
            if (!await store.LeaveAsync(me.Id, ct))
                return Results.Problem("You are the only administrator. Make somebody else an administrator first.", statusCode: 409);
            await http.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting(AuthRegistration.SignInLimit);

        var second = app.MapGroup("/api/two-factor").RequireAuthorization();

        second.MapGet("/", async (CurrentUser me, Store store, CancellationToken ct) => new
        {
            On = (await store.FindUserAsync(me.Id, ct))?.TwoFactorSecret is not null,
            RecoveryCodes = await store.CountRecoveryCodesAsync(me.Id, ct),
        });

        second.MapPost("/start", async (TwoFactorInput input, CurrentUser me, Store store, TwoFactor twoFactor, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (await store.FindUserAsync(me.Id, ct) is not { } user) return Results.NotFound();
            if (!Matches(hasher, user, input.Password)) return Results.Problem("The password is wrong.", statusCode: 400);
            return user.TwoFactorSecret is null ? Results.Ok(twoFactor.Start(user))
                : Results.Problem("Two-step sign-in is already on. Turn it off first.", statusCode: 409);
        }).RequireRateLimiting(AuthRegistration.SignInLimit);

        second.MapPost("/confirm", async (TwoFactorInput input, CurrentUser me, HttpContext http, Store store, TwoFactor twoFactor, CancellationToken ct) =>
        {
            if (await store.FindUserAsync(me.Id, ct) is not { } user) return Results.NotFound();
            if (user.TwoFactorSecret is not null) return Results.Problem("Two-step sign-in is already on.", statusCode: 409);
            var stamp = Guid.NewGuid();
            if (await twoFactor.ConfirmAsync(user, input.Ticket, input.Code, stamp, ct) is not { } codes)
                return Results.Problem("That code is wrong. Check that the clock of your phone is right.", statusCode: 400);
            await http.SignInAsync(CurrentUser.ToPrincipal(user with { Stamp = stamp }));
            return Results.Ok(new { RecoveryCodes = codes });
        }).RequireRateLimiting(AuthRegistration.SignInLimit);

        second.MapPost("/off", async (TwoFactorInput input, CurrentUser me, HttpContext http, Store store, TwoFactor twoFactor, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (await store.FindUserAsync(me.Id, ct) is not { } user) return Results.NotFound();
            if (user.TwoFactorSecret is null) return Results.NoContent();
            if (!Matches(hasher, user, input.Password)) return Results.Problem("The password is wrong.", statusCode: 400);
            if (await twoFactor.ProblemAsync(user, input.Code, ct) is { } wrong) return Results.Problem(wrong, statusCode: 400);
            var stamp = Guid.NewGuid();
            await store.SetTwoFactorAsync(user.Id, null, 0, [], stamp, ct);
            await http.SignInAsync(CurrentUser.ToPrincipal(user with { Stamp = stamp }));
            return Results.NoContent();
        }).RequireRateLimiting(AuthRegistration.SignInLimit);

        var users = app.MapGroup("/api/users").RequireAuthorization(CurrentUser.AdminPolicy);

        users.MapGet("/", async (Store store, CancellationToken ct) => (await store.ListUsersAsync(ct)).Select(Public));

        users.MapPost("/", async (UserInput input, Store store, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (Problem(input.Name, input.Password) is { } problem) return problem;
            var user = NewUser(input.Name!, hasher.HashPassword("", input.Password!), input.IsAdmin, CleanRoles(input.Roles));
            return await store.SaveUserAsync(user, ct) ? Results.Ok(Public(user)) : NameTaken();
        });

        users.MapPut("/{id:guid}", async (Guid id, UserInput input, CurrentUser me, Store store, PasswordHasher<string> hasher, CancellationToken ct) =>
        {
            if (await store.FindUserAsync(id, ct) is not { } user) return Results.NotFound();
            // Nobody can lock themselves out, so there is always at least one working administrator.
            if (id == me.Id && (!input.IsAdmin || input.Disabled))
                return Results.Problem("You cannot disable yourself or give up your own administrator rights.", statusCode: 400);
            var newPassword = !string.IsNullOrEmpty(input.Password);
            if (Problem(input.Name, newPassword ? input.Password : new string('-', MinPasswordLength)) is { } problem) return problem;
            user = user with { Name = input.Name!.Trim(), IsAdmin = input.IsAdmin, Roles = CleanRoles(input.Roles), Disabled = input.Disabled, Pending = user.Pending && input.Disabled };
            if (newPassword) user = user with { PasswordHash = hasher.HashPassword("", input.Password!), Stamp = Guid.NewGuid() };
            if (!await store.SaveUserAsync(user, ct)) return NameTaken();
            // For people who lost their phone. Nobody can do this to themselves, as that would skip the code.
            if (input.ResetTwoFactor && id != me.Id && user.TwoFactorSecret is not null)
            {
                await store.SetTwoFactorAsync(id, null, 0, [], Guid.NewGuid(), ct);
                user = user with { TwoFactorSecret = null };
            }
            return Results.Ok(Public(user));
        });

        users.MapDelete("/{id:guid}", async (Guid id, CurrentUser me, Store store, CancellationToken ct) =>
            id == me.Id ? Results.Problem("You cannot delete your own account.", statusCode: 400)
            : await store.DeleteUserAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        var settings = app.MapGroup("/api/settings").RequireAuthorization(CurrentUser.AdminPolicy);

        settings.MapGet("/", async (Store store, CancellationToken ct) => new { SignUp = await store.GetSignUpAsync(ct) });

        settings.MapPut("/", async (SettingsInput input, Store store, CancellationToken ct) =>
        {
            if (!SignUp.IsValid(input.SignUp)) return Results.Problem("Choose closed, approval or open.", statusCode: 400);
            await store.SetSignUpAsync(input.SignUp!, ct);
            return Results.NoContent();
        });

        var roles = app.MapGroup("/api/roles").RequireAuthorization(CurrentUser.AdminPolicy);

        roles.MapGet("/", (Store store, CancellationToken ct) => store.ListRolesAsync(ct));

        roles.MapPut("/", async (RoleInput input, Store store, CancellationToken ct) =>
        {
            // Commas separate roles in the forms for people and agents.
            if (CleanRoles([input.NewName ?? ""]) is not [{ Length: <= 50 } newName] || newName.Contains(','))
                return Results.Problem("A role needs a name of at most 50 characters without commas.", statusCode: 400);
            var existing = await store.ListRolesAsync(ct);
            var isNew = string.IsNullOrEmpty(input.Name);
            if (!isNew && existing.All(r => r.Name != input.Name)) return Results.NotFound();
            if (newName != input.Name && existing.Any(r => r.Name == newName))
                return Results.Problem("There already is a role with this name.", statusCode: 409);
            var members = (input.Users ?? []).Distinct().ToArray();
            if (isNew && members.Length == 0)
                return Results.Problem("Give a new role to at least one person.", statusCode: 400);
            await store.SaveRoleAsync(isNew ? newName : input.Name!, newName, members, ct);
            return Results.NoContent();
        });

        // The name can contain a slash, so it is not part of the path.
        roles.MapDelete("/", async (string name, Store store, CancellationToken ct) =>
        {
            await store.DeleteRoleAsync(name, ct);
            return Results.NoContent();
        });
    }

    private static readonly Lazy<string> UnknownUserHash = new(() => new PasswordHasher<string>().HashPassword("", Guid.NewGuid().ToString()));

    private static bool Matches(PasswordHasher<string> hasher, UserRecord user, string? password) =>
        password is { Length: > 0 and <= MaxPasswordLength } && hasher.VerifyHashedPassword("", user.PasswordHash, password) != PasswordVerificationResult.Failed;

    private static UserRecord NewUser(string name, string hash, bool isAdmin, string[] roles) =>
        new(Guid.NewGuid(), name.Trim(), hash, isAdmin, roles, false, Guid.NewGuid(), DateTime.UtcNow);

    /// <summary>What the browser may see: everything but the password hash, session stamp and second secret.</summary>
    private static object Public(UserRecord u) => new { u.Id, u.Name, u.IsAdmin, u.Roles, u.Disabled, u.Pending, TwoFactor = u.TwoFactorSecret is not null, u.CreatedAt };

    internal static string[] CleanRoles(string[]? roles) =>
        [.. (roles ?? []).Select(r => r.Trim().ToLowerInvariant()).Where(r => r.Length > 0).Distinct()];

    private static IResult NameTaken() => Results.Problem("That name is already in use.", statusCode: 409);

    private static IResult? Problem(string? name, string? password) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100 ? Results.Problem("Enter a name of at most 100 characters.", statusCode: 400)
        : password is null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength
            ? Results.Problem($"The password needs {MinPasswordLength} to {MaxPasswordLength} characters.", statusCode: 400)
        : null;
}
