using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Agents;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Api;

/// <summary>
/// Streams replies as server-sent events: <c>warning</c>, <c>tool</c>, <c>thought</c> and <c>text</c> as they happen,
/// then <c>done</c> or <c>error</c>.
/// </summary>
public static class ChatApi
{
    private const int GuestHistory = 20;
    private const int MaxEarlierFiles = 10;
    private const int GuestMessageLength = 4000;

    public sealed record ChatInput(Guid AgentId, Guid? ConversationId, string? Message, Attachments.Input[]? Attachments);
    public sealed record GuestMessage(string? Role, string? Content);
    public sealed record GuestInput(Guid AgentId, GuestMessage[]? Messages);

    /// <summary>What a reply needs, so that endpoints can ask for it as a single service.</summary>
    public sealed record Services(Store Store, AgentBuilder Builder, ChatClients Clients, ChatTitles Titles, ChatMemory Memory, ILogger<Services> Log);

    public static void MapChatApi(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/chat", ChatAsync).RequireAuthorization();

        // Separate from the reply, so that nobody has to wait for a title before asking the next question.
        app.MapPost("/api/conversations/{id:guid}/title", SuggestTitleAsync).RequireAuthorization();

        app.MapGet("/api/guest/agents", async (Store store, CancellationToken ct) =>
            (await store.ListAgentsAsync(ct)).Where(CurrentUser.Guest.CanUse).Select(a => new { a.Id, a.Name, a.Description }));

        // Guests' chats are not stored: the browser keeps the conversation and sends it along each time.
        app.MapPost("/api/guest/chat", GuestChatAsync).AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<GuestLimiter>().Take(context.HttpContext) is { } reason
                ? Results.Problem(reason, statusCode: StatusCodes.Status429TooManyRequests) : await next(context));

        app.MapGet("/api/guest/limits", (HttpContext http, GuestLimiter limiter) => new { Today = limiter.LeftToday(http), Minute = limiter.LeftThisMinute(http) });
    }

    private static async Task<IResult> ChatAsync(ChatInput input, CurrentUser user, HttpContext http, Services services, CancellationToken ct)
    {
        var store = services.Store;
        var question = input.Message?.Trim();
        if (string.IsNullOrEmpty(question))
            return Results.Problem("The message is empty.", statusCode: 400);
        if (await store.FindAgentAsync(input.AgentId, ct) is not { } agent || !user.CanUse(agent))
            return Results.NotFound();
        if (input.ConversationId is { } existing
            && (await store.FindConversationAsync(existing, ct) is not { } found || found.AgentId != agent.Id || found.OwnerId != user.Id))
            return Results.NotFound();

        List<Attachment> files;
        try
        {
            files = await Task.Run(() => Attachments.Read(input.Attachments ?? []), ct);
        }
        catch (FormatException ex)
        {
            return Results.Problem(ex.Message, statusCode: 400);
        }

        var conversationId = input.ConversationId ?? Guid.NewGuid();
        var (recalled, until) = await services.Memory.RecallAsync(agent, conversationId, ct);
        var history = await store.ListMessagesAsync(conversationId, ChatMemory.MaxMessages, ct, after: until);
        var earlier = await store.ListAttachmentsAsync(conversationId, MaxEarlierFiles, ct);
        List<(string, string, IReadOnlyList<Attachment>)> turns = [];
        if (recalled.Length > 0)
        {
            turns.Add(("user", recalled, [.. earlier.Where(a => a.MessageId <= until).Select(a => a.File)]));
            turns.Add(("assistant", "Thank you, I will keep them in mind.", []));
        }
        turns.AddRange(history.Select(m => (m.Role, m.Content, (IReadOnlyList<Attachment>)[.. earlier.Where(a => a.MessageId == m.Id).Select(a => a.File)])));
        turns.Add(("user", question, files));
        var limit = await services.Clients.AttachedCharactersAsync(agent, ct);
        var (messages, shortened) = Attachments.Combine(turns, limit);
        string[] warnings = shortened ? [$"The attached text is too long for this model. It only reads the first {limit:N0} characters."] : [];

        return await ReplyAsync(agent, user, messages, warnings, http, services, async (answer, thoughts) =>
        {
            if (input.ConversationId is null)
                await store.CreateConversationAsync(conversationId, agent.Id, user.Id, ChatTitles.FromQuestion(question), ct);
            var messageId = await store.AddTurnAsync(conversationId, question, answer, thoughts, files, ct);
            services.Memory.CondenseLater(agent, conversationId, user.Id);
            return new { conversationId, messageId };
        }, ct);
    }

    /// <summary>Names a chat that still carries its first question as the title. Otherwise returns the title it has.</summary>
    private static async Task<IResult> SuggestTitleAsync(Guid id, CurrentUser user, Services services, CancellationToken ct)
    {
        var store = services.Store;
        if (await store.FindConversationAsync(id, ct) is not { } chat || chat.OwnerId != user.Id
            || await store.FindAgentAsync(chat.AgentId, ct) is not { } agent || !user.CanUse(agent))
            return Results.NotFound();

        if (await store.ListMessagesAsync(id, 3, ct) is [{ Role: "user" } question, { Role: "assistant" } answer]
            && chat.Title == ChatTitles.FromQuestion(question.Content))
        {
            var meter = new UsageMeter();
            try
            {
                if (await services.Titles.SuggestAsync(agent, question.Content, answer.Content, meter, ct) is { } title)
                    await store.ReplaceTitleAsync(id, chat.Title, title, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                services.Log.LogWarning(ex, "Naming a chat of agent {AgentId} failed", agent.Id); // The question stays the title.
            }
            finally
            {
                await SaveUsageAsync(agent, user, meter, services);
            }
        }
        return Results.Ok(new { (await store.FindConversationAsync(id, ct) ?? chat).Title });
    }

    private static async Task<IResult> GuestChatAsync(GuestInput input, HttpContext http, Services services, CancellationToken ct)
    {
        var messages = input.Messages ?? [];
        if (messages.Length is 0 or > GuestHistory || messages[^1].Role != "user"
            || messages.Any(m => m.Role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(m.Content) || m.Content.Length > GuestMessageLength))
            return Results.Problem($"Send at most {GuestHistory} messages of at most {GuestMessageLength:N0} characters, ending with a question.", statusCode: 400);
        if (await services.Store.FindAgentAsync(input.AgentId, ct) is not { } agent || !CurrentUser.Guest.CanUse(agent))
            return Results.NotFound();

        return await ReplyAsync(agent, CurrentUser.Guest, [.. messages.Select(m => new ChatMessage(new ChatRole(m.Role!), m.Content))],
            [], http, services, (_, _) => Task.FromResult<object>(new { }), ct);
    }

    private static async Task<IResult> ReplyAsync(AgentRecord agent, CurrentUser user, List<ChatMessage> messages, string[] warnings, HttpContext http,
        Services services, Func<string, string, Task<object>> save, CancellationToken ct)
    {
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        await http.Response.StartAsync(ct);

        var meter = new UsageMeter();
        try
        {
            await using var runnable = await services.Builder.BuildAsync(agent, user, meter, ct);
            foreach (var message in warnings.Concat(runnable.Warnings))
                await SendAsync("warning", new { message });

            var answer = new StringBuilder();
            var thoughts = new StringBuilder();
            ChatFinishReason? finish = null;
            await foreach (var update in runnable.Agent.RunStreamingAsync(messages, cancellationToken: ct))
            {
                finish = (update.RawRepresentation as ChatResponseUpdate)?.FinishReason ?? finish;
                foreach (var call in update.Contents.OfType<FunctionCallContent>())
                    await SendAsync("tool", new { call.Name });
                foreach (var thought in update.Contents.OfType<TextReasoningContent>().Where(t => t.Text.Length > 0))
                {
                    thoughts.Append(thought.Text);
                    await SendAsync("thought", new { thought.Text });
                }
                if (update.Text.Length > 0)
                {
                    answer.Append(update.Text);
                    await SendAsync("text", new { update.Text });
                }
            }

            // Small models sometimes stop after thinking. Asking for the conclusion is safer than starting over,
            // which would use the tools a second time.
            if (answer.Length == 0 && thoughts.Length > 0)
            {
                using var client = await services.Clients.ForAgentAsync(agent with { Thinking = false }, meter, ct);
                List<ChatMessage> conclude = [new(ChatRole.System, agent.Instructions), .. messages, new(ChatRole.Assistant, thoughts.ToString()),
                    new(ChatRole.User, "Those were your thoughts, which I cannot see. Now give me the answer to my question.")];
                await foreach (var update in client.GetStreamingResponseAsync(conclude, cancellationToken: ct))
                {
                    finish = update.FinishReason ?? finish;
                    if (update.Text.Length == 0) continue;
                    answer.Append(update.Text);
                    await SendAsync("text", new { update.Text });
                }
            }

            if (answer.Length > 0 && finish == ChatFinishReason.Length)
                await SendAsync("warning", new { message = "The answer stops here because it reached the longest length allowed." });
            if (answer.Length == 0)
                await SendAsync("error", new { message = "The model returned an empty reply. Please try again." });
            else
                await SendAsync("done", await save(answer.ToString(), thoughts.ToString()));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The browser closed the connection or pressed Stop.
        }
        catch (Exception ex)
        {
            // The response has already started, so the failure has to travel inside the stream.
            services.Log.LogError(ex, "Reply failed for agent {AgentId}", agent.Id);
            var hint = messages.Any(m => m.Contents.Any(c => c is DataContent)) ? " It may not be able to read pictures." : "";
            await SendAsync("error", new { message = $"The model could not answer.{hint} Check the application log for the reason." });
        }
        finally
        {
            // Tokens were spent even when the reply failed or was stopped, so this does not depend on the request.
            await SaveUsageAsync(agent, user, meter, services);
        }
        return Results.Empty;

        async Task SendAsync(string type, object data)
        {
            await http.Response.WriteAsync($"event: {type}\ndata: {JsonSerializer.Serialize(data, JsonSerializerOptions.Web)}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }

    private static async Task SaveUsageAsync(AgentRecord agent, CurrentUser user, UsageMeter meter, Services services)
    {
        try
        {
            foreach (var (model, tokens) in meter.Totals)
                await services.Store.AddUsageAsync(user.IsGuest ? null : user.Id, agent.Id, model, tokens.Input, tokens.Output, CancellationToken.None);
        }
        catch (Exception ex)
        {
            services.Log.LogWarning(ex, "Saving the token use of agent {AgentId} failed", agent.Id);
        }
    }
}
