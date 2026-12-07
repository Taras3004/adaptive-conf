using System.Text.Json.Serialization;
using AdaptiveConf.API.Connections;
using AdaptiveConf.API.Hosting;
using AdaptiveConf.API.Hubs;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;
using AdaptiveConf.Application.Services;
using AdaptiveConf.Infrastructure.Audit;
using AdaptiveConf.Infrastructure.Eligibility;
using AdaptiveConf.Infrastructure.Metrics;

var builder = WebApplication.CreateBuilder(args);

// ---------- Вузол ----------

// Адреса, за якою інші вузли знайдуть цей бекенд: Node:Endpoint або перша адреса з --urls
var endpoint = new Uri(builder.Configuration["Node:Endpoint"] ?? ToReachable(
    (builder.Configuration["urls"] ?? "http://localhost:5150").Split(';')[0]));

var identity = new NodeIdentity
{
    ParticipantId = Guid.NewGuid(),
    DisplayName = builder.Configuration["Node:DisplayName"] ?? $"Node-{endpoint.Port}",
    Endpoint = endpoint,
};

builder.Services.AddSingleton(identity);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(builder.Configuration.GetSection("Room").Get<RoomOptions>() ?? new RoomOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Heartbeat").Get<HeartbeatOptions>() ?? new HeartbeatOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Audit").Get<AuditRepositoryOptions>()
    ?? new AuditRepositoryOptions { DatabasePath = $"audit-{endpoint.Port}.db" });

// Порти
builder.Services.AddSingleton<RoomHubConnection>();
builder.Services.AddSingleton<IRoomHubConnection>(sp => sp.GetRequiredService<RoomHubConnection>());
builder.Services.AddSingleton<IFrontendHubConnection, FrontendHubConnection>();
builder.Services.AddSingleton<IRelayElector, RelayElector>();
builder.Services.AddSingleton<ISystemMetricsReceiver, SystemMetricsReceiver>();
builder.Services.AddSingleton<IEligibilityChecker, EligibilityChecker>();
builder.Services.AddSingleton<IAuditRepository, AuditRepository>();

// Сервіси Application
builder.Services.AddSingleton<RoomStateStore>();
builder.Services.AddSingleton<MetricsService>();
builder.Services.AddSingleton<AuditService>();
builder.Services.AddSingleton<FailoverHandler>();
builder.Services.AddSingleton<ReconnectionService>();
builder.Services.AddSingleton<HeartbeatService>();
builder.Services.AddHostedService<NodeLoop>();

// ---------- Веб ----------

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services
    .AddSignalR(options => options.EnableDetailedErrors = builder.Environment.IsDevelopment())
    .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Angular-фронтенди на будь-якому локальному порту (кілька вікон — кілька вузлів)
builder.Services.AddCors(options =>
{
    options.AddPolicy("CorsPolicy", policy =>
    {
        policy.SetIsOriginAllowed(origin => Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback)
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials();
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("CorsPolicy");
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapHub<ChatHub>("/hub");
app.MapHub<FrontendHub>("/hubs/frontend");
app.MapHub<RoomHub>("/" + RoomHubConnection.HubPath);

app.Logger.LogInformation("Node {ParticipantId} ({DisplayName}) reachable at {Endpoint}",
    identity.ParticipantId, identity.DisplayName, identity.Endpoint);

await app.RunAsync();

// 0.0.0.0 / + / * — адреси прослуховування, а не адреси, за якими до вузла можна підключитися
static string ToReachable(string url) =>
    url.Replace("://0.0.0.0", "://localhost").Replace("://+", "://localhost").Replace("://*", "://localhost");
