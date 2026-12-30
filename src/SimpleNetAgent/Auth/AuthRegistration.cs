using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Auth;

public static class AuthRegistration
{
    public const string SignInLimit = "sign-in";
    public const string GuestLimit = "guest";
    public const string SignUpLimit = "sign-up";

    public static void AddAccounts(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<PasswordHasher<string>>();
        services.AddSingleton<TwoFactor>();

        // Without a fixed place for these keys, every new container would sign everybody out.
        var protection = services.AddDataProtection().SetApplicationName("SimpleNetAgent");
        if (configuration["KeysPath"] is { Length: > 0 } path)
            protection.PersistKeysToFileSystem(new DirectoryInfo(path));

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "simple-net-agent";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict; // Other sites cannot make a signed-in browser call the API.
            options.ExpireTimeSpan = TimeSpan.FromDays(7);
            options.SlidingExpiration = true;
            options.Events.OnRedirectToLogin = context => Status(context.HttpContext, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context => Status(context.HttpContext, StatusCodes.Status403Forbidden);
            options.Events.OnValidatePrincipal = RefreshAsync;
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(CurrentUser.AdminPolicy, policy => policy.RequireAssertion(c => CurrentUser.IsAdministrator(c.User)));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            var perMinute = configuration.GetValue("Guests:RepliesPerMinute", 5);
            var perDay = configuration.GetValue("Guests:RepliesPerDay", 200);
            options.AddPolicy(GuestLimit, http => RateLimitPartition.Get(
                http.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => RateLimiter.CreateChained(
                    new FixedWindowRateLimiter(new() { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) }),
                    new FixedWindowRateLimiter(new() { PermitLimit = perDay, Window = TimeSpan.FromDays(1) }))));
            options.AddPolicy(SignUpLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromHours(1) }));
            options.AddPolicy(SignInLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    /// <summary>Reloads the user on every request, so a changed role, password or disabled account counts at once.</summary>
    private static async Task RefreshAsync(CookieValidatePrincipalContext context)
    {
        var store = context.HttpContext.RequestServices.GetRequiredService<Store>();
        var user = context.Principal is { } principal && CurrentUser.From(principal) is { } current
            ? await store.FindUserAsync(current.Id, context.HttpContext.RequestAborted)
            : null;
        if (user is null || user.Disabled || !CurrentUser.HasStamp(context.Principal!, user.Stamp))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
            return;
        }
        context.ReplacePrincipal(CurrentUser.ToPrincipal(user));
    }

    private static Task Status(HttpContext http, int code)
    {
        http.Response.StatusCode = code;
        return Task.CompletedTask;
    }
}
