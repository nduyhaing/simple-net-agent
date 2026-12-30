using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using QRCoder;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Auth;

/// <summary>Sign-in with a second step: a code from an authenticator app, or one of the recovery codes.</summary>
public sealed class TwoFactor(Store store, IDataProtectionProvider protection) : IDisposable
{
    private const string Issuer = "Simple Net Agent";
    private const int RecoveryCodes = 10;

    private readonly IDataProtector _secrets = protection.CreateProtector("two-factor");
    private readonly ITimeLimitedDataProtector _tickets = protection.CreateProtector("two-factor-setup").ToTimeLimitedDataProtector();

    // Counts per account, so that somebody who knows a password cannot guess codes from many addresses.
    private readonly PartitionedRateLimiter<Guid> _attempts = PartitionedRateLimiter.Create<Guid, Guid>(id =>
        RateLimitPartition.GetFixedWindowLimiter(id, _ => new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(15) }));

    /// <param name="Ticket">Holds the secret, encrypted, until the first code proves that the app has it.</param>
    public sealed record Setup(string Secret, string Picture, string Ticket);

    public Setup Start(UserRecord user)
    {
        var secret = RandomNumberGenerator.GetBytes(20);
        var text = OneTimeCode.ToBase32(secret);
        var address = $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{Uri.EscapeDataString(user.Name)}?secret={text}&issuer={Uri.EscapeDataString(Issuer)}";
        using var code = QRCodeGenerator.GenerateQrCode(address, QRCodeGenerator.ECCLevel.M);
        using var picture = new PngByteQRCode(code);
        return new(text, "data:image/png;base64," + Convert.ToBase64String(picture.GetGraphic(5)),
            _tickets.Protect($"{user.Id}|{Convert.ToBase64String(secret)}", TimeSpan.FromMinutes(15)));
    }

    /// <summary>Turns the second step on. Returns the recovery codes, or null when the code or ticket is not right.</summary>
    public async Task<string[]?> ConfirmAsync(UserRecord user, string? ticket, string? code, Guid newStamp, CancellationToken ct)
    {
        byte[] secret;
        try
        {
            if (_tickets.Unprotect(ticket ?? "").Split('|') is not [var id, var stored] || id != user.Id.ToString()) return null;
            secret = Convert.FromBase64String(stored);
        }
        catch (CryptographicException)
        {
            return null;
        }
        if (OneTimeCode.FindStep(secret, Clean(code), DateTimeOffset.UtcNow) is not { } step) return null;

        var recovery = Enumerable.Range(0, RecoveryCodes).Select(_ => OneTimeCode.ToBase32(RandomNumberGenerator.GetBytes(10))).ToArray();
        await store.SetTwoFactorAsync(user.Id, _secrets.Protect(Convert.ToBase64String(secret)), step, [.. recovery.Select(Hash)], newStamp, ct);
        return [.. recovery.Select(c => string.Join('-', c.Chunk(4).Select(part => new string(part))))];
    }

    /// <summary>Returns what is wrong, or null when the code is right. Every code works once.</summary>
    public async Task<string?> ProblemAsync(UserRecord user, string? code, CancellationToken ct)
    {
        var given = Clean(code);
        if (given.Length == 0) return "Enter the code from your authenticator app, or a recovery code.";
        using var lease = _attempts.AttemptAcquire(user.Id);
        if (!lease.IsAcquired) return "Too many codes were tried. Wait 15 minutes.";

        var right = given.Length == 6
            ? Reveal(user.TwoFactorSecret!) is { } secret && OneTimeCode.FindStep(secret, given, DateTimeOffset.UtcNow) is { } step
                && await store.UseTwoFactorStepAsync(user.Id, step, ct)
            : await store.UseRecoveryCodeAsync(user.Id, Hash(given), ct);
        return right ? null : "That code is wrong or was already used.";
    }

    public void Dispose() => _attempts.Dispose();

    /// <summary>Null when the key volume was replaced. The recovery codes still work then.</summary>
    private byte[]? Reveal(string protectedSecret)
    {
        try { return Convert.FromBase64String(_secrets.Unprotect(protectedSecret)); }
        catch (CryptographicException) { return null; }
    }

    private static string Clean(string? code) => code is null or { Length: > 100 } ? "" : code.Replace(" ", "").Replace("-", "").ToUpperInvariant();

    // The codes are long and random, so a fast hash is enough.
    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
