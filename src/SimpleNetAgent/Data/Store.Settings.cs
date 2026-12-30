namespace SimpleNetAgent.Data;

/// <summary>Who may create an account without an administrator.</summary>
public static class SignUp
{
    public const string Closed = "closed";
    /// <summary>People can ask for an account; an administrator has to approve it.</summary>
    public const string Approval = "approval";
    public const string Open = "open";

    public static bool IsValid(string? value) => value is Closed or Approval or Open;
}

public sealed partial class Store
{
    private const string SettingsSchema = """
        CREATE TABLE IF NOT EXISTS settings (name text PRIMARY KEY, value text NOT NULL);
        """;

    public async Task<string> GetSignUpAsync(CancellationToken ct) =>
        (await QueryAsync("SELECT value FROM settings WHERE name = 'sign_up'", r => r.GetString(0), ct)).FirstOrDefault(SignUp.Closed);

    public Task SetSignUpAsync(string value, CancellationToken ct) => ExecuteAsync(
        "INSERT INTO settings (name, value) VALUES ('sign_up', $1) ON CONFLICT (name) DO UPDATE SET value = $1", ct, value);
}
