using System.ClientModel;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Api;

public static class ProviderApi
{
    /// <param name="ApiKey">Empty keeps the stored key.</param>
    public sealed record ProviderInput(string? Name, string? Kind, string? Endpoint, string? ApiKey, string[]? Models);

    public static void MapProviderApi(this IEndpointRouteBuilder app)
    {
        var providers = app.MapGroup("/api/providers").RequireAuthorization(CurrentUser.AdminPolicy);

        providers.MapGet("/", async (Store store, CancellationToken ct) => (await store.ListProvidersAsync(ct)).Select(Public));

        providers.MapPost("/", (ProviderInput input, Store store, ChatClients clients, CancellationToken ct) =>
            SaveAsync(null, input, store, clients, ct));

        providers.MapPut("/{id:guid}", async (Guid id, ProviderInput input, Store store, ChatClients clients, CancellationToken ct) =>
            await store.FindProviderAsync(id, ct) is { } existing ? await SaveAsync(existing, input, store, clients, ct) : Results.NotFound());

        providers.MapDelete("/{id:guid}", async (Guid id, Store store, CancellationToken ct) => await store.DeleteProviderAsync(id, ct) switch
        {
            true => Results.NoContent(),
            false => Results.NotFound(),
            null => Results.Problem("Agents still use this provider. Give them another one first.", statusCode: 409),
        });

        // Asks the service itself, which also proves that the address and key work.
        providers.MapPost("/{id:guid}/models", async (Guid id, Store store, ChatClients clients, ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (await store.FindProviderAsync(id, ct) is not { } provider) return Results.NotFound();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                return Results.Ok(await clients.ListModelsAsync(provider, timeout.Token));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                loggers.CreateLogger("Providers").LogWarning(ex, "Listing the models of provider {ProviderId} failed", id);
                var reason = ex is ClientResultException { Status: 401 or 403 } ? "It refused the API key."
                    : ex is ClientResultException { Status: > 0 } answer ? $"It answered with error {answer.Status}."
                    : "It could not be reached.";
                return Results.Problem($"{provider.Name} did not list its models. {reason}", statusCode: 502);
            }
        });
    }

    private static async Task<IResult> SaveAsync(ProviderRecord? existing, ProviderInput input, Store store, ChatClients clients, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return Bad("A provider needs a name.");
        if (ProviderKinds.Find(input.Kind) is not { } kind) return Bad("Choose the kind of provider.");
        if (!ProviderKinds.IsWebAddress(input.Endpoint)) return Bad("The address must start with http:// or https://.");
        string[] models = [.. (input.Models ?? []).Select(m => m.Trim()).Where(m => m.Length > 0).Distinct()];
        if (models.Length == 0) return Bad("List at least one model.");

        var endpoint = input.Endpoint!.Trim();
        var key = string.IsNullOrWhiteSpace(input.ApiKey) ? existing?.ProtectedKey : clients.Protect(input.ApiKey.Trim());
        // Otherwise a stored key could be read by pointing its provider at another server.
        if (existing?.ProtectedKey is not null && string.IsNullOrWhiteSpace(input.ApiKey) && endpoint != existing.Endpoint)
            return Bad("Enter the API key again when you change the address.");
        if (kind.NeedsKey && key is null) return Bad($"{kind.Label} needs an API key.");

        var provider = new ProviderRecord(existing?.Id ?? Guid.NewGuid(), input.Name.Trim(), kind.Id, endpoint, key, models);
        await store.SaveProviderAsync(provider, ct);
        return Results.Ok(Public(provider));
    }

    /// <summary>The key never goes back to the browser, only whether there is one.</summary>
    private static object Public(ProviderRecord p) => new { p.Id, p.Name, p.Kind, p.Endpoint, HasKey = p.ProtectedKey is not null, p.Models };

    private static IResult Bad(string message) => Results.Problem(message, statusCode: 400);
}
