using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Agents;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Api;

public static class ChatApi
{
    private const int HistoryLimit = 20;

    public sealed record ChatInput(Guid AgentId, Guid? ConversationId, string? Message);

    /// <summary>
    /// Streams one reply as server-sent events: <c>warning</c>, <c>tool</c> and <c>text</c> as they happen,
    /// then <c>done</c> (with the conversation id) or <c>error</c>.
    /// </summary>
    public static void MapChatApi(this IEndpointRouteBuilder app) => app.MapPost("/api/chat", ChatAsync).RequireAuthorization();

    private static async Task<IResult> ChatAsync(
        ChatInput input, CurrentUser user, HttpContext http, Store store, AgentBuilder builder, ILoggerFactory loggers, CancellationToken ct)
    {
        var question = input.Message?.Trim();
        if (string.IsNullOrEmpty(question))
            return Results.Problem("The message is empty.", statusCode: 400);
        if (await store.FindAgentAsync(input.AgentId, ct) is not { } record || !user.CanUse(record))
            return Results.NotFound();
        if (input.ConversationId is { } existing
            && (await store.FindConversationAsync(existing, ct) is not { } found || found.AgentId != record.Id || found.OwnerId != user.Id))
            return Results.NotFound();

        var conversationId = input.ConversationId ?? Guid.NewGuid();
        var history = input.ConversationId is null ? [] : await store.ListMessagesAsync(conversationId, HistoryLimit, ct);
        List<ChatMessage> messages = [.. history.Select(m => new ChatMessage(new ChatRole(m.Role), m.Content)), new(ChatRole.User, question)];

        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        await http.Response.StartAsync(ct);

        try
        {
            await using var runnable = await builder.BuildAsync(record, user, ct);
            foreach (var message in runnable.Warnings)
                await SendAsync("warning", new { message });
            var answer = new StringBuilder();
            await foreach (var update in runnable.Agent.RunStreamingAsync(messages, cancellationToken: ct))
            {
                foreach (var call in update.Contents.OfType<FunctionCallContent>())
                    await SendAsync("tool", new { call.Name });
                if (update.Text.Length > 0)
                {
                    answer.Append(update.Text);
                    await SendAsync("text", new { update.Text });
                }
            }

            if (answer.Length == 0)
            {
                await SendAsync("error", new { message = "The model returned an empty reply. Please try again." });
                return Results.Empty;
            }
            if (input.ConversationId is null)
                await store.CreateConversationAsync(conversationId, record.Id, user.Id, TitleFrom(question), ct);
            var messageId = await store.AddTurnAsync(conversationId, question, answer.ToString(), ct);
            await SendAsync("done", new { conversationId, messageId });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The browser closed the connection or pressed Stop.
        }
        catch (Exception ex)
        {
            // The response has already started, so the failure has to travel inside the stream.
            loggers.CreateLogger("Chat").LogError(ex, "Reply failed for agent {AgentId}", record.Id);
            await SendAsync("error", new { message = "The model could not answer. Check the application log for the reason." });
        }
        return Results.Empty;

        async Task SendAsync(string type, object data)
        {
            await http.Response.WriteAsync($"event: {type}\ndata: {JsonSerializer.Serialize(data, JsonSerializerOptions.Web)}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }

    internal static string TitleFrom(string question)
    {
        var line = question.ReplaceLineEndings(" ");
        return line.Length <= 60 ? line : line[..59].TrimEnd() + "…";
    }
}
