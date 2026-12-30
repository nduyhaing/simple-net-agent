using Npgsql;

namespace SimpleNetAgent.Data;

public sealed record SkillRecord(Guid Id, string Name, string Description, string Body, string[] Files);

public sealed partial class Store
{
    private const string SkillSchema = """
        CREATE TABLE IF NOT EXISTS skills (
            id uuid PRIMARY KEY,
            name text NOT NULL,
            description text NOT NULL,
            body text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE UNIQUE INDEX IF NOT EXISTS skills_by_name ON skills (lower(name));
        CREATE TABLE IF NOT EXISTS skill_files (
            skill_id uuid NOT NULL REFERENCES skills ON DELETE CASCADE,
            path text NOT NULL,
            content text NOT NULL,
            PRIMARY KEY (skill_id, path));
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS skills uuid[] NOT NULL DEFAULT '{}';
        """;

    public Task<List<SkillRecord>> ListSkillsAsync(CancellationToken ct) => QueryAsync("""
        SELECT s.id, s.name, s.description, s.body, ARRAY(SELECT f.path FROM skill_files f WHERE f.skill_id = s.id ORDER BY f.path)
        FROM skills s ORDER BY lower(s.name)
        """, ReadSkill, ct);

    /// <summary>Adds a skill, or replaces the one with the same name so that agents keep using it.</summary>
    public async Task<Guid> SaveSkillAsync(string name, string description, string body, IReadOnlyDictionary<string, string> files, CancellationToken ct) =>
        (await QueryAsync("""
            WITH saved AS (
                INSERT INTO skills (id, name, description, body) VALUES ($1, $2, $3, $4)
                ON CONFLICT (lower(name)) DO UPDATE SET name = $2, description = $3, body = $4 RETURNING id),
            removed AS (DELETE FROM skill_files f USING saved WHERE f.skill_id = saved.id AND f.path <> ALL ($5)),
            added AS (
                INSERT INTO skill_files (skill_id, path, content)
                SELECT saved.id, file.path, file.content FROM saved, unnest($5, $6) AS file (path, content)
                ON CONFLICT (skill_id, path) DO UPDATE SET content = excluded.content)
            SELECT id FROM saved
            """, r => r.GetGuid(0), ct, Guid.NewGuid(), name, description, body, files.Keys.ToArray(), files.Values.ToArray()))[0];

    public async Task<string?> ReadSkillFileAsync(Guid skillId, string path, CancellationToken ct) =>
        (await QueryAsync("SELECT content FROM skill_files WHERE skill_id = $1 AND path = $2", r => r.GetString(0), ct, skillId, path)).FirstOrDefault();

    public async Task<Agents.SkillPackage?> FindSkillAsync(Guid id, CancellationToken ct)
    {
        if ((await ListSkillsAsync(ct)).Find(s => s.Id == id) is not { } skill) return null;
        var files = await QueryAsync("SELECT path, content FROM skill_files WHERE skill_id = $1 ORDER BY path", r => (Path: r.GetString(0), Text: r.GetString(1)), ct, id);
        return new(skill.Name, skill.Description, skill.Body, files.ToDictionary(f => f.Path, f => f.Text));
    }

    /// <summary>Deletes the skill and takes it away from the agents that used it.</summary>
    public async Task<bool> DeleteSkillAsync(Guid id, CancellationToken ct) => (await QueryAsync("""
        WITH freed AS (UPDATE agents SET skills = array_remove(skills, $1) WHERE $1 = ANY (skills))
        DELETE FROM skills WHERE id = $1 RETURNING id
        """, r => r.GetGuid(0), ct, id)).Count > 0;

    private static SkillRecord ReadSkill(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4));
}
