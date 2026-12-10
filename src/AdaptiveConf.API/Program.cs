using System.Net;
using System.Text.Json.Serialization;
using AdaptiveConf.API.Connections;
using AdaptiveConf.API.Hosting;
using AdaptiveConf.API.Hubs;
using AdaptiveConf.Application;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;
using AdaptiveConf.Application.Services;
using AdaptiveConf.Infrastructure.Audit;
using AdaptiveConf.Infrastructure.Eligibility;
using AdaptiveConf.Infrastructure.Metrics;
using ElectronNET.API;
using ElectronNET.API.Entities;

var builder = WebApplication.CreateBuilder(args);

// ---------- Вузол ----------

// Локальний порт FrontendHub: Node:Port або порт першої адреси з --urls. Kestrel слухає лише 127.0.0.1:
// вхідних портів на мережевих інтерфейсах немає, вузли спілкуються через DataChannel своїх фронтендів.
int port = builder.Configuration.GetValue<int?>("Node:Port")
    ?? new Uri((builder.Configuration["urls"] ?? "http://127.0.0.1:5150").Split(';')[0]
        .Replace("://+", "://localhost").Replace("://*", "://localhost")).Port;

builder.WebHost.UseUrls();
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, port));

// Node:Electron=true — вузол відкриває власне вікно Electron з фронтендом із wwwroot (той самий процес).
// Без прапорця — звичайний бекенд (ng serve або браузер на http://127.0.0.1:{port}).
if (builder.Configuration.GetValue<bool>("Node:Electron"))
{
    builder.UseElectron(args, async () =>
    {
        var window = await Electron.WindowManager.CreateWindowAsync(new BrowserWindowOptions
        {
            Width = 1280,
            Height = 900,
            Show = false,
            Title = $"AdaptiveConf :{port}",
            WebPreferences = new WebPreferences
            {
                // Інакше StatsCollector у фоновому вікні сповільнюється
                BackgroundThrottling = false,
                // ElectronNET за замовчуванням вмикає Node у сторінці: тоді SignalR-клієнт вважає себе Node.js
                // і Angular не стартує (білий екран). IPC не потрібен — сторінка звичайна, як у браузері.
                NodeIntegration = false,
                ContextIsolation = true,
            },
        }, $"http://127.0.0.1:{port}/");
        window.OnReadyToShow += () => window.Show();
    });
}

// ParticipantId генерується при кожному запуску: рестарт застосунку = новий учасник (відоме обмеження)
var identity = new NodeIdentity
{
    ParticipantId = Guid.NewGuid(),
    DisplayName = builder.Configuration["Node:DisplayName"] ?? $"Node-{port}",
};

// iceServers для фронтенду (PeerManager, ControlChannel); TURN — лише через конфіг
IReadOnlyList<IceServerConfig> iceServers = builder.Configuration.GetSection("Node:IceServers").Get<IceServerConfig[]>()
    ?? [new IceServerConfig { Urls = ["stun:stun.l.google.com:19302"] }];

builder.Services.AddSingleton(identity);
builder.Services.AddSingleton(iceServers);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(builder.Configuration.GetSection("Room").Get<RoomOptions>() ?? new RoomOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Heartbeat").Get<HeartbeatOptions>() ?? new HeartbeatOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Audit").Get<AuditRepositoryOptions>()
    ?? new AuditRepositoryOptions { DatabasePath = $"audit-{port}.db" });

// Порти
builder.Services.AddSingleton<RoomHubConnection>();
builder.Services.AddSingleton<IRoomHubConnection>(sp => sp.GetRequiredService<RoomHubConnection>());
builder.Services.AddSingleton<FrontendHubConnection>();
builder.Services.AddSingleton<IFrontendHubConnection>(sp => sp.GetRequiredService<FrontendHubConnection>());
builder.Services.AddSingleton<IPeerMessageSender>(sp => sp.GetRequiredService<FrontendHubConnection>());
builder.Services.AddSingleton<IRelayElector, RelayElector>();
builder.Services.AddSingleton<ISystemMetricsReceiver, SystemMetricsReceiver>();
builder.Services.AddSingleton<IEligibilityChecker, EligibilityChecker>();
builder.Services.AddSingleton<IAuditRepository, AuditRepository>();
builder.Services.AddSingleton(new ExperimentOptions { Port = port });
builder.Services.AddSingleton<ExperimentRecorder>();

// Сервіси Application
builder.Services.AddApplicationDependencies();
builder.Services.AddHostedService<NodeLoop>();

// ---------- Веб ----------

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services
    .AddSignalR(options =>
    {
        options.EnableDetailedErrors = builder.Environment.IsDevelopment();
        // JoinRoom чекає JoinResult до 10 с; ReceiveFromNetwork того ж клієнта не має стояти за ним у черзі
        options.MaximumParallelInvocationsPerClient = 2;
    })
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

app.MapHub<FrontendHub>("/hubs/frontend");

app.Logger.LogInformation("Node {ParticipantId} ({DisplayName}) listening on http://127.0.0.1:{Port}",
    identity.ParticipantId, identity.DisplayName, port);

await app.RunAsync();
