using System.Threading.RateLimiting;

namespace SimpleNetAgent.Auth;

/// <summary>How many replies guests get, for each address they come from. Unlike the built-in policies, it can tell what is left.</summary>
public sealed class GuestLimiter(IConfiguration configuration) : IDisposable
{
    public sealed record Allowance(long Left, int Of);

    private readonly int _perMinute = configuration.GetValue("Guests:RepliesPerMinute", 5);
    private readonly int _perDay = configuration.GetValue("Guests:RepliesPerDay", 200);
    private readonly PartitionedRateLimiter<string> _minute = Windows(configuration.GetValue("Guests:RepliesPerMinute", 5), TimeSpan.FromMinutes(1));
    private readonly PartitionedRateLimiter<string> _day = Windows(configuration.GetValue("Guests:RepliesPerDay", 200), TimeSpan.FromDays(1));

    /// <summary>Counts a question. Returns null when it may be answered, otherwise why not.</summary>
    public string? Take(HttpContext http)
    {
        // The minute goes first, so that somebody who asks too fast does not use up the day.
        using var minute = _minute.AttemptAcquire(Address(http));
        if (!minute.IsAcquired) return "Guests are asking too fast. Wait a minute and try again.";
        using var day = _day.AttemptAcquire(Address(http));
        return day.IsAcquired ? null : "Guests have no messages left for today. Sign in, or come back tomorrow.";
    }

    public Allowance LeftToday(HttpContext http) => new(_day.GetStatistics(Address(http))?.CurrentAvailablePermits ?? _perDay, _perDay);

    public Allowance LeftThisMinute(HttpContext http) => new(_minute.GetStatistics(Address(http))?.CurrentAvailablePermits ?? _perMinute, _perMinute);

    public void Dispose()
    {
        _minute.Dispose();
        _day.Dispose();
    }

    private static string Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "";

    private static PartitionedRateLimiter<string> Windows(int permits, TimeSpan window) => PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window }));
}
