using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Nunam.API;
using Nunam.API.Agents;
using Nunam.API.Auth;
using Nunam.API.Endpoints;
using Nunam.API.Metrics;
using Nunam.API.Services;
using Nunam.Core.AI;
using Nunam.Core.Data;
using Nunam.Core.Metrics;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SearchOptions>(builder.Configuration.GetSection(SearchOptions.SectionName));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.SectionName));
builder.Services.Configure<DocumentPreviewOptions>(builder.Configuration.GetSection(DocumentPreviewOptions.SectionName));
builder.Services.Configure<FaceOptions>(builder.Configuration.GetSection(FaceOptions.SectionName));
builder.Services.Configure<ImageSearchOptions>(builder.Configuration.GetSection(ImageSearchOptions.SectionName));
var auth = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
var metrics = builder.Configuration.GetSection(MetricsOptions.SectionName).Get<MetricsOptions>() ?? new MetricsOptions();

builder.Services.AddDbContext<NunamDbContext>(opt => opt
    .UseNpgsql(builder.Configuration.GetConnectionString("Postgres"), npg => npg.UseVector())
    .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

builder.Services.AddNunamAI(builder.Configuration);
builder.Services.AddScoped<SearchService>();
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddHostedService<DescribeProviderSeeder>();
builder.Services.AddSingleton<ThumbnailService>();
builder.Services.AddSingleton<FileRelay>();
builder.Services.AddSingleton<FaceWorkerStatus>();
builder.Services.AddSingleton<ImageSearch>();
builder.Services.AddScoped<FaceGrouping>();
builder.Services.AddScoped<FileTools>();
builder.Services.AddScoped<Assistant>();
builder.Services.AddMcpServer(o =>
    {
        o.ServerInfo = new ModelContextProtocol.Protocol.Implementation { Name = "Nunam", Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0" };
        o.ServerInstructions = McpTools.Instructions;
    })
    // Stateless: each request stands alone, so any API instance can answer and nothing is kept between calls.
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<McpTools>()
    .WithRequestFilters(f => f.AddListToolsFilter(McpTools.HideReadingWhenOff));
builder.Services.AddHttpClient<DocumentConverter>(c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddMemoryCache(o => o.SizeLimit = 64 * 1024 * 1024);

builder.Services.AddSingleton<Passwords>();
builder.Services.AddSingleton<SetupCode>();
builder.Services.AddHostedService<SetupCodeAnnouncer>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<MachineScope>();
builder.Services.AddSingleton<IndexerPackages>();
builder.Services.AddHostedService<MaintenanceWorker>();
builder.Services.AddSingleton<IndexStats>();

builder.Services
    .AddAuthentication(SessionAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null)
    .AddScheme<AuthenticationSchemeOptions, AgentAuthenticationHandler>(AgentAuthenticationHandler.SchemeName, null)
    .AddScheme<AuthenticationSchemeOptions, AccessTokenAuthenticationHandler>(AccessTokenAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization(Policies.Add);

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(Policies.PasswordAttempts, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = auth.SignInAttemptsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
});

if (auth.TrustForwardedHeaders)
{
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.ForwardLimit = 1;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

Metrics.SuppressDefaultMetrics(new SuppressDefaultMetricOptions { SuppressDebugMetrics = true, SuppressEventCounters = true, SuppressMeters = true });
MeterAdapter.StartListening(new MeterAdapterOptions { InstrumentFilterPredicate = i => i.Meter.Name == "System.Runtime" });
Metrics.CreateGauge("nunam_build_info", "The running build; always 1.", "version")
    .WithLabels(typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0").Set(1);

var app = builder.Build();

app.UseMetricsPort(metrics);
if (metrics.Enabled) app.Services.GetRequiredService<IndexStats>().Register();

if (auth.TrustForwardedHeaders) app.UseForwardedHeaders();
// Explicit, so the request metrics below see each request's route template.
app.UseRouting();
app.UseHttpMetrics(o => o.ReduceStatusCodeCardinality());

app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = ex => ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
});
app.UseApiSecurityHeaders();
app.UseTokenOnlyCors();
app.UseCsrfHeaderCheck();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapAuthEndpoints();
app.MapUserEndpoints();
app.MapMachineAccessEndpoints();
app.MapSearchEndpoints();
app.MapFileEndpoints();
app.MapPeopleEndpoints();
app.MapStatusEndpoints();
app.MapIndexerEndpoints();
app.MapEnrollmentEndpoints();
app.MapAgentIndexerEndpoints();
app.MapAgentWorkerEndpoints();
app.MapAIEndpoints();
app.MapJobEndpoints();
app.MapDiskUsageEndpoints();
app.MapAssistantEndpoints();
app.MapAccessTokenEndpoints();
app.MapOAuthEndpoints();
app.MapMcp("/api/mcp").RequireAuthorization(Policies.Mcp);

app.Run();
