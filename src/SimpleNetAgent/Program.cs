using Npgsql;
using SimpleNetAgent;
using SimpleNetAgent.Agents;
using SimpleNetAgent.Api;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;
using SimpleNetAgent.Llm;

var builder = WebApplication.CreateBuilder(args);

builder.AddMonitoring();

var postgres = builder.Configuration.GetConnectionString("Postgres");
if (string.IsNullOrWhiteSpace(postgres))
    throw new InvalidOperationException("ConnectionStrings:Postgres is not set.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres));
builder.Services.AddSingleton<Store>();
builder.Services.AddLlm(builder.Configuration);
builder.Services.AddSingleton<KnowledgeBase>();
builder.Services.AddSingleton<PageReader>();
builder.Services.AddHostedService(services => services.GetRequiredService<PageReader>());
builder.Services.AddHostedService<GraphReader>();
builder.Services.AddSingleton<WebTools>();
builder.Services.AddSingleton<ToolBox>();
builder.Services.AddSingleton<McpConnector>();
builder.Services.AddSingleton<AgentBuilder>();
builder.Services.AddSingleton<ChatTitles>();
builder.Services.AddSingleton<ChatMemory>();
builder.Services.AddSingleton<ChatApi.Services>();
builder.Services.AddAccounts(builder.Configuration);
builder.Services.AddProblemDetails();

var app = builder.Build();
await app.Services.GetRequiredService<Store>().InitializeAsync();

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapGet("/healthz", () => "ok");
app.MapAccountApi();
app.MapProviderApi();
app.MapMcpApi();
app.MapSkillApi();
app.MapAgentApi();
app.MapChatApi();
app.MapConversationApi();
app.Run();
