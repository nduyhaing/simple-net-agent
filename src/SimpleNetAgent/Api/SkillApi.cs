using SimpleNetAgent.Agents;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Api;

public static class SkillApi
{
    private const int MaxUploadBytes = 5_000_000;

    public static void MapSkillApi(this IEndpointRouteBuilder app)
    {
        var skills = app.MapGroup("/api/skills").RequireAuthorization(CurrentUser.AdminPolicy);

        skills.MapGet("/", (Store store, CancellationToken ct) => store.ListSkillsAsync(ct));

        // The header keeps other websites from sending this request, as for documents.
        skills.MapPost("/", async (HttpRequest request, Store store, CancellationToken ct) =>
        {
            if (!request.Headers.ContainsKey("X-File-Name"))
                return Results.Problem("The X-File-Name header is missing.", statusCode: 400);
            if (request.ContentLength is null or > MaxUploadBytes)
                return Results.Problem($"A skill can have at most {MaxUploadBytes / 1_000_000} MB.", statusCode: 413);
            using var file = new MemoryStream();
            await request.Body.CopyToAsync(file, ct);
            try
            {
                var skill = SkillPackage.Read(file.ToArray());
                var id = await store.SaveSkillAsync(skill.Name, skill.Description, skill.Body, skill.Files, ct);
                return Results.Ok(new { Id = id, skill.Name });
            }
            catch (FormatException ex)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }
        });

        skills.MapGet("/{id:guid}", async (Guid id, Store store, CancellationToken ct) =>
            await store.FindSkillAsync(id, ct) is { } skill ? Results.Ok(skill) : Results.NotFound());

        skills.MapGet("/{id:guid}/export", async (Guid id, Store store, CancellationToken ct) =>
            await store.FindSkillAsync(id, ct) is { } skill ? Results.File(skill.ToZip(), "application/zip", FileName(skill.Name)) : Results.NotFound());

        skills.MapDelete("/{id:guid}", async (Guid id, Store store, CancellationToken ct) =>
            await store.DeleteSkillAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }

    private static string FileName(string skill) =>
        string.Concat(skill.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')).Trim('-') is { Length: > 0 } name ? name + ".zip" : "skill.zip";
}
