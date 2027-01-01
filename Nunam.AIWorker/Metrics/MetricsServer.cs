using System.Net;
using System.Reflection;
using Microsoft.Extensions.Options;
using Nunam.Core.Metrics;
using Prometheus;

namespace Nunam.AIWorker.Metrics
{
    /// <summary>
    /// Answers <c>/healthz</c> and, with the bearer token, <c>/metrics</c> on <see cref="MetricsOptions.Port"/>.
    /// The worker has no other HTTP server, so a plain listener is enough.
    /// </summary>
    public sealed class MetricsServer(IOptions<MetricsOptions> options, ILogger<MetricsServer> logger) : BackgroundService
    {
        private readonly MetricsOptions _options = options.Value;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_options.Port is not int port) return;
            if (!_options.Enabled)
            {
                logger.LogWarning("Metrics:Token is not set, so /metrics is off; port {Port} answers /healthz only", port);
            }

            var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0";
            Prometheus.Metrics.CreateGauge("nunam_build_info", "The running build; always 1.", "version").WithLabels(version).Set(1);

            using var listener = new HttpListener();
            listener.Prefixes.Add($"http://+:{port}/");
            listener.Start();
            using var stop = stoppingToken.Register(listener.Stop);

            while (!stoppingToken.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                _ = Task.Run(() => AnswerAsync(context, stoppingToken), CancellationToken.None);
            }
        }

        private async Task AnswerAsync(HttpListenerContext context, CancellationToken stoppingToken)
        {
            using var response = context.Response;
            try
            {
                var path = context.Request.Url?.AbsolutePath;
                if (context.Request.HttpMethod != "GET")
                {
                    response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                }
                else if (path == "/healthz")
                {
                    response.ContentType = "text/plain";
                    await response.OutputStream.WriteAsync("ok"u8.ToArray(), stoppingToken);
                }
                else if (path != "/metrics" || !_options.Enabled)
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                }
                else if (!_options.Accepts(context.Request.Headers["Authorization"]))
                {
                    response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    response.AddHeader("WWW-Authenticate", "Bearer");
                }
                else
                {
                    response.ContentType = "text/plain; version=0.0.4; charset=utf-8";
                    await Prometheus.Metrics.DefaultRegistry.CollectAndExportAsTextAsync(response.OutputStream, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or OperationCanceledException)
            {
                logger.LogDebug(ex, "A metrics request ended early");
            }
        }
    }
}
