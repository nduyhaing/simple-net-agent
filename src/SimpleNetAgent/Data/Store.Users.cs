using Npgsql;

namespace SimpleNetAgent.Data;

/// <param name="TwoFactorSecret">Encrypted by <see cref="Auth.TwoFactor"/>. Null when a password is enough. Only <see cref="Store.SetTwoFactorAsync"/> changes it.</param>
/// <param name="Pending">True until an administrator approves an account people created themselves. It is disabled until then.</param>
/// <param name="Stamp">Changes with the password, which signs out every older session.</param>
public sealed record UserRecord(Guid Id, string Name, string PasswordHash, bool IsAdmin, string[] Roles, bool Disabled, Guid Stamp, DateTime CreatedAt,
    bool Pending = false, string? TwoFactorSecret = null);

public sealed record RoleRecord(string Name, Guid[] Users, string[] Agents);

public sealed partial class Store
{
    private const string UserSchema = """
        CREATE TABLE IF NOT EXISTS users (
            id uuid PRIMARY KEY,
            name text NOT NULL,
            password_hash text NOT NULL,
            is_admin boolean NOT NULL,
            roles text[] NOT NULL,
            disabled boolean NOT NULL DEFAULT false,
            stamp uuid NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE UNIQUE INDEX IF NOT EXISTS users_by_name ON users (lower(name));
        ALTER TABLE users ADD COLUMN IF NOT EXISTS pending boolean NOT NULL DEFAULT false;
        ALTER TABLE users ADD COLUMN IF NOT EXISTS two_factor_secret text;
        ALTER TABLE users ADD COLUMN IF NOT EXISTS two_factor_step bigint NOT NULL DEFAULT 0;
        ALTER TABLE users ADD COLUMN IF NOT EXISTS recovery_codes text[] NOT NULL DEFAULT '{}';
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS access text NOT NULL DEFAULT 'members';
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS roles text[] NOT NULL DEFAULT '{}';
        ALTER TABLE conversations ADD COLUMN IF NOT EXISTS owner_id uuid REFERENCES users ON DELETE CASCADE;
        CREATE INDEX IF NOT EXISTS conversations_by_owner ON conversations (owner_id, updated_at DESC);
        """;

    private const string UserColumns = "id, name, password_hash, is_admin, roles, disabled, stamp, created_at, pending, two_factor_secret";

    public async Task<bool> HasUsersAsync(CancellationToken ct) =>
        (await QueryAsync("SELECT EXISTS (SELECT 1 FROM users)", r => r.GetBoolean(0), ct))[0];

    public Task<List<UserRecord>> ListUsersAsync(CancellationToken ct) =>
        QueryAsync($"SELECT {UserColumns} FROM users ORDER BY lower(name)", ReadUser, ct);

    public async Task<UserRecord?> FindUserAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {UserColumns} FROM users WHERE id = $1", ReadUser, ct, id)).FirstOrDefault();

    public async Task<UserRecord?> FindUserByNameAsync(string name, CancellationToken ct) =>
        (await QueryAsync($"SELECT {UserColumns} FROM users WHERE lower(name) = lower($1)", ReadUser, ct, name)).FirstOrDefault();

    /// <summary>
    /// Creates the first administrator and hands over chats from before accounts existed.
    /// Returns false when somebody else got there first; the table lock makes that check safe.
    /// </summary>
    public async Task<bool> CreateFirstAdminAsync(UserRecord user, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync("LOCK TABLE users IN EXCLUSIVE MODE");
        var created = await RunAsync("""
            INSERT INTO users (id, name, password_hash, is_admin, roles, stamp)
            SELECT $1, $2, $3, true, '{}', $4 WHERE NOT EXISTS (SELECT 1 FROM users)
            """, user.Id, user.Name, user.PasswordHash, user.Stamp) == 1;
        if (created)
            await RunAsync("UPDATE conversations SET owner_id = $1 WHERE owner_id IS NULL", user.Id);
        await transaction.CommitAsync(ct);
        return created;

        async Task<int> RunAsync(string sql, params object[] args)
        {
            await using var command = Command(sql, args);
            command.Connection = connection;
            return await command.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>Returns false when the name is taken.</summary>
    public async Task<bool> SaveUserAsync(UserRecord u, CancellationToken ct)
    {
        try
        {
            await ExecuteAsync("""
                INSERT INTO users (id, name, password_hash, is_admin, roles, disabled, stamp, pending) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                ON CONFLICT (id) DO UPDATE SET name = $2, password_hash = $3, is_admin = $4, roles = $5, disabled = $6, stamp = $7, pending = $8
                """, ct, u.Id, u.Name, u.PasswordHash, u.IsAdmin, u.Roles, u.Disabled, u.Stamp, u.Pending);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    public async Task<bool> DeleteUserAsync(Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM users WHERE id = $1", ct, id) > 0;

    /// <summary>For people who delete themselves. Returns false for the last administrator who can still sign in.</summary>
    public async Task<bool> LeaveAsync(Guid id, CancellationToken ct) => await ExecuteAsync("""
        DELETE FROM users WHERE id = $1 AND (NOT is_admin OR EXISTS (SELECT 1 FROM users WHERE id <> $1 AND is_admin AND NOT disabled))
        """, ct, id) > 0;

    // ---- Second step ----

    /// <summary>Turns the second step on, or off with a null secret. The new stamp signs out every other session.</summary>
    public Task SetTwoFactorAsync(Guid id, string? secret, long step, string[] recoveryCodes, Guid stamp, CancellationToken ct) => ExecuteAsync(
        "UPDATE users SET two_factor_secret = $2, two_factor_step = $3, recovery_codes = $4, stamp = $5 WHERE id = $1", ct, id, secret, step, recoveryCodes, stamp);

    /// <summary>Returns false when a code of this or a later step was already used.</summary>
    public async Task<bool> UseTwoFactorStepAsync(Guid id, long step, CancellationToken ct) =>
        await ExecuteAsync("UPDATE users SET two_factor_step = $2 WHERE id = $1 AND two_factor_step < $2", ct, id, step) > 0;

    public async Task<bool> UseRecoveryCodeAsync(Guid id, string hash, CancellationToken ct) =>
        await ExecuteAsync("UPDATE users SET recovery_codes = array_remove(recovery_codes, $2) WHERE id = $1 AND $2 = ANY (recovery_codes)", ct, id, hash) > 0;

    public async Task<int> CountRecoveryCodesAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync("SELECT cardinality(recovery_codes) FROM users WHERE id = $1", r => r.GetInt32(0), ct, id)).FirstOrDefault();

    // ---- Roles ----

    /// <summary>Roles exist by being given to people or agents. This lists both for each.</summary>
    public Task<List<RoleRecord>> ListRolesAsync(CancellationToken ct) => QueryAsync("""
        WITH used AS (SELECT unnest(roles) AS name FROM users UNION SELECT unnest(roles) FROM agents)
        SELECT name, ARRAY(SELECT u.id FROM users u WHERE used.name = ANY (u.roles) ORDER BY lower(u.name)),
               ARRAY(SELECT a.name FROM agents a WHERE used.name = ANY (a.roles) ORDER BY lower(a.name))
        FROM used ORDER BY name
        """, r => new RoleRecord(r.GetString(0), r.GetFieldValue<Guid[]>(1), r.GetFieldValue<string[]>(2)), ct);

    /// <summary>Gives the role to exactly these people, and renames it everywhere when the new name differs.</summary>
    public Task SaveRoleAsync(string name, string newName, Guid[] users, CancellationToken ct) => ExecuteAsync("""
        WITH renamed AS (UPDATE agents SET roles = array_replace(roles, $1, $2) WHERE $1 = ANY (roles) AND $1 <> $2)
        UPDATE users SET roles = CASE WHEN id = ANY ($3) THEN array_append(array_remove(roles, $1), $2) ELSE array_remove(roles, $1) END
        WHERE id = ANY ($3) OR $1 = ANY (roles)
        """, ct, name, newName, users);

    /// <summary>Takes the role away from people and agents. An agent that is left without a role is open to administrators only.</summary>
    public Task DeleteRoleAsync(string name, CancellationToken ct) => ExecuteAsync("""
        WITH freed AS (UPDATE agents SET roles = array_remove(roles, $1) WHERE $1 = ANY (roles))
        UPDATE users SET roles = array_remove(roles, $1) WHERE $1 = ANY (roles)
        """, ct, name);

    private static UserRecord ReadUser(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetFieldValue<string[]>(4), r.GetBoolean(5), r.GetGuid(6), r.GetDateTime(7),
        r.GetBoolean(8), r.IsDBNull(9) ? null : r.GetString(9));
}
