using System.Diagnostics;
using Prometheus;

namespace Nunam.AIWorker.Metrics
{
    /// <summary>What only the worker sees: how its models answer. Job counts and durations come from the API, which settles every job.</summary>
    public static class WorkerMetrics
    {
        // Embeddings answer in well under a second; a large vision model on a busy GPU can take minutes.
        private static readonly double[] Buckets = [0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 20, 40, 80, 160, 320];

        private static readonly Histogram RequestDuration = Prometheus.Metrics.CreateHistogram(
            "nunam_model_request_duration_seconds", "Time a model took to answer one request that succeeded.",
            new HistogramConfiguration { LabelNames = ["op", "provider", "model"], Buckets = Buckets });

        private static readonly Counter RequestErrors = Prometheus.Metrics.CreateCounter(
            "nunam_model_request_errors_total", "Model requests that failed, timed out or answered with nothing.",
            "op", "provider", "model");

        private static readonly Counter Tokens = Prometheus.Metrics.CreateCounter(
            "nunam_model_tokens_total", "Tokens describe providers reported for the descriptions they wrote.",
            "provider", "model", "direction");

        public static async Task<T> TimeAsync<T>(string op, string provider, string model, Func<Task<T>> call, CancellationToken cancellationToken)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = await call();
                RequestDuration.WithLabels(op, provider, model).Observe(Stopwatch.GetElapsedTime(start).TotalSeconds);
                return result;
            }
            catch when (!cancellationToken.IsCancellationRequested)
            {
                RequestErrors.WithLabels(op, provider, model).Inc();
                throw;
            }
        }

        public static void CountTokens(string provider, string model, long input, long output)
        {
            Tokens.WithLabels(provider, model, "input").Inc(input);
            Tokens.WithLabels(provider, model, "output").Inc(output);
        }
    }
}
