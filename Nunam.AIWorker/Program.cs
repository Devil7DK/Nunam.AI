using Nunam.AIWorker;
using Nunam.AIWorker.Metrics;
using Nunam.AIWorker.Workers;
using Nunam.Core.Agents;
using Nunam.Core.AI;
using Nunam.Core.Metrics;
using Prometheus;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<AIWorkerOptions>(
    builder.Configuration.GetSection(AIWorkerOptions.SectionName));

// Jobs and files come from the API, signed in with the worker token.
var server = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
if (string.IsNullOrWhiteSpace(server.Token))
{
    throw new InvalidOperationException($"{ServerOptions.SectionName}:Token is missing: set it to the API's Agents:WorkerToken.");
}
builder.Services.AddSingleton(new WorkerServer(AgentHttp.Create(server, TimeSpan.FromSeconds(100))));

// Embeddings, backend chosen from the "AI" config section. Describe providers come from the API.
builder.Services.AddNunamAI(builder.Configuration);

builder.Services.AddSingleton<SafetyChecks>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SafetyChecks>());

builder.Services.Configure<MetricsOptions>(builder.Configuration.GetSection(MetricsOptions.SectionName));
builder.Services.AddHostedService<MetricsServer>();
Metrics.SuppressDefaultMetrics(new SuppressDefaultMetricOptions { SuppressDebugMetrics = true, SuppressEventCounters = true, SuppressMeters = true });
MeterAdapter.StartListening(new MeterAdapterOptions { InstrumentFilterPredicate = i => i.Meter.Name == "System.Runtime" });

// Queue consumers.
builder.Services.AddHostedService<ClassifyWorker>();
builder.Services.AddHostedService<DescribeWorker>();
builder.Services.AddHostedService<EmbedWorker>();
builder.Services.AddHostedService<FaceWorker>();
builder.Services.AddHostedService<ImageEmbedWorker>();

var host = builder.Build();
host.Run();
