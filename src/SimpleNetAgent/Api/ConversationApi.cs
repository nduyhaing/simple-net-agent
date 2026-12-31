using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Api;

/// <summary>Everything people do with their own chats. Other people's chats look as if they did not exist, also to administrators.</summary>
public static class ConversationApi
{
    private const int MaxPreferences = 2000;

    public sealed record TitleInput(string? Title);
    public sealed record SearchInput(string? Text);
    public sealed record RatingInput(int Rating, string? Comment);
    /// <param name="MessageId">An answer to share alone. Null shares the whole chat.</param>
    public sealed record ShareInput(int Days, long? MessageId = null);
    public sealed record TokenInput(string? Token);
    public sealed record PreferencesInput(string? Text);

    public static void MapConversationApi(this IEndpointRouteBuilder app)
    {
        var chats = app.MapGroup("/api/conversations").RequireAuthorization();

        chats.MapGet("/{id:guid}/messages", (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            WithOwnAsync(id, user, store, ct, async _ => Results.Ok(await store.ListMessagesAsync(id, 500, ct))));

        chats.MapPut("/{id:guid}", (Guid id, TitleInput input, CurrentUser user, Store store, CancellationToken ct) =>
            WithOwnAsync(id, user, store, ct, async _ =>
            {
                if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 100)
                    return Results.Problem("Enter a title of at most 100 characters.", statusCode: 400);
                await store.RenameConversationAsync(id, input.Title.Trim(), ct);
                return Results.NoContent();
            }));

        chats.MapDelete("/{id:guid}", (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            WithOwnAsync(id, user, store, ct, async _ => await store.DeleteConversationAsync(id, ct) ? Results.NoContent() : Results.NotFound()));

        // POST, so that the words people search for do not end up in addresses and logs.
        chats.MapPost("/search", async (SearchInput input, CurrentUser user, Store store, CancellationToken ct) =>
            input.Text?.Trim() is { Length: >= 2 and <= 200 } text
                ? Results.Ok(await store.SearchConversationsAsync(user.Id, text, ct))
                : Results.Problem("Enter 2 to 200 characters to search for.", statusCode: 400));

        app.MapPut("/api/messages/{id:long}/rating", async (long id, RatingInput input, CurrentUser user, Store store, CancellationToken ct) =>
        {
            var comment = input.Comment?.Trim() ?? "";
            if (input.Rating is < -1 or > 1 || comment.Length > 1000)
                return Results.Problem("A rating is -1, 0 or 1, with a comment of at most 1,000 characters.", statusCode: 400);
            return await store.RateMessageAsync(id, user.Id, input.Rating, comment, ct) ? Results.NoContent() : Results.NotFound();
        }).RequireAuthorization();

        app.MapGet("/api/feedback", (Store store, CancellationToken ct) => store.ListFeedbackAsync(ct)).RequireAuthorization(CurrentUser.AdminPolicy);

        app.MapGet("/api/stats", async (int? days, DateOnly? from, DateOnly? to, Store store, CancellationToken ct) =>
        {
            var last = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var first = from ?? last.AddDays(1 - Math.Clamp(days ?? 30, 1, 366));
            if (first > last) return Results.Problem("The first day comes after the last one.", statusCode: 400);
            return Results.Ok(new
            {
                Total = await store.UsageTotalAsync(first, last, ct),
                ByDay = await store.UsageByDayAsync(first, last, ct),
                ByAgent = await store.UsageByAgentAsync(first, last, ct),
                ByUser = await store.UsageByUserAsync(first, last, ct),
                ByModel = await store.UsageByModelAsync(first, last, ct),
                Prices = await store.ListPricesAsync(ct),
            });
        }).RequireAuthorization(CurrentUser.AdminPolicy);

        app.MapPut("/api/prices", async (ModelPrice input, Store store, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Model) || input.Model.Length > 200) return Results.Problem("Name the model.", statusCode: 400);
            if (input is { Input: null, Output: null })
            {
                await store.DeletePriceAsync(input.Model, ct);
                return Results.NoContent();
            }
            if (input is not { Input: >= 0 and <= 100_000, Output: >= 0 and <= 100_000 })
                return Results.Problem("Give both prices, from 0 to 100,000 dollars.", statusCode: 400);
            await store.SavePriceAsync(input.Model, input.Input.Value, input.Output.Value, ct);
            return Results.NoContent();
        }).RequireAuthorization(CurrentUser.AdminPolicy);

        chats.MapGet("/{id:guid}/shares", (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            WithOwnAsync(id, user, store, ct, async _ => Results.Ok(await store.ListSharesAsync(user.Id, id, ct))));

        chats.MapPost("/{id:guid}/shares", (Guid id, ShareInput input, CurrentUser user, Store store, CancellationToken ct) =>
            WithOwnAsync(id, user, store, ct, async _ =>
            {
                if (WrongDays(input.Days) is { } wrong) return wrong;
                var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                if (input.MessageId is { } answer)
                    return await store.CreateAnswerShareAsync(Guid.NewGuid(), Hash(token), id, answer, input.Days, ct) ? Results.Ok(new { Token = token }) : Results.NotFound();
                return await store.CreateShareAsync(Guid.NewGuid(), Hash(token), id, input.Days, ct)
                    ? Results.Ok(new { Token = token })
                    : Results.Problem("This chat is still empty.", statusCode: 400);
            }));

        app.MapGet("/api/shares", (CurrentUser user, Store store, CancellationToken ct) => store.ListSharesAsync(user.Id, null, ct)).RequireAuthorization();

        app.MapPut("/api/shares/{id:guid}", async (Guid id, ShareInput input, CurrentUser user, Store store, CancellationToken ct) =>
            WrongDays(input.Days) is { } wrong ? wrong
            : await store.ExtendShareAsync(id, user.Id, input.Days, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization();

        app.MapDelete("/api/shares/{id:guid}", async (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            await store.DeleteShareAsync(id, user.Id, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization();

        // Needs no account: whoever has the link may read the chat.
        app.MapPost("/api/shared", async (TokenInput input, Store store, CancellationToken ct) =>
            await store.OpenShareAsync(Hash(input.Token ?? ""), ct) is var (title, messages)
                ? Results.Ok(new { title, messages })
                : Results.Problem("This link does not work. It may have expired or been withdrawn.", statusCode: 404));

        app.MapGet("/api/preferences", async (CurrentUser user, Store store, CancellationToken ct) =>
            new { Text = await store.GetPreferencesAsync(user.Id, ct) }).RequireAuthorization();

        app.MapPut("/api/preferences", async (PreferencesInput input, CurrentUser user, Store store, CancellationToken ct) =>
        {
            var text = input.Text?.Trim() ?? "";
            if (text.Length > MaxPreferences)
                return Results.Problem($"Preferences can have at most {MaxPreferences:N0} characters.", statusCode: 400);
            await store.SavePreferencesAsync(user.Id, text, ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }

    private static async Task<IResult> WithOwnAsync(Guid id, CurrentUser user, Store store, CancellationToken ct, Func<ConversationRecord, Task<IResult>> action) =>
        await store.FindConversationAsync(id, ct) is { } chat && chat.OwnerId == user.Id ? await action(chat) : Results.NotFound();

    private static IResult? WrongDays(int days) =>
        days is < 1 or > 90 ? Results.Problem("A link works for 1 to 90 days.", statusCode: 400) : null;

    /// <summary>Only the hash is stored, so a leaked database does not open shared chats.</summary>
    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
