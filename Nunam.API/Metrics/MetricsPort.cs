using Nunam.Core.Metrics;
using Prometheus;

namespace Nunam.API.Metrics
{
    public static class MetricsPort
    {
        /// <summary>
        /// Answers <c>/metrics</c>, with the bearer token, on <see cref="MetricsOptions.Port"/> and nothing else there:
        /// that port is published to the LAN, past the proxy whose forwarded headers the API trusts.
        /// </summary>
        public static void UseMetricsPort(this WebApplication app, MetricsOptions options)
        {
            if (options.Port is not int port) return;
            if (!options.Enabled)
            {
                app.Logger.LogWarning("Metrics:Token is not set, so /metrics is off on port {Port}", port);
            }

            app.MapWhen(context => context.Connection.LocalPort == port, branch => branch.Run(async context =>
            {
                if (!options.Enabled || !HttpMethods.IsGet(context.Request.Method) || context.Request.Path != "/metrics")
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                if (!options.Accepts(context.Request.Headers.Authorization))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    return;
                }
                context.Response.ContentType = "text/plain; version=0.0.4; charset=utf-8";
                await Prometheus.Metrics.DefaultRegistry.CollectAndExportAsTextAsync(context.Response.Body, context.RequestAborted);
            }));
        }
    }
}
