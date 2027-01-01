using Nunam.Core.Agents;
using Nunam.Core.Entities;
using Prometheus;

namespace Nunam.API.Metrics
{
    /// <summary>Jobs as the agents settle them. Every result, from indexers and the AI worker alike, comes through the API.</summary>
    public static class JobMetrics
    {
        private static readonly Counter Processed = Prometheus.Metrics.CreateCounter(
            "nunam_jobs_processed_total", "Jobs an agent sent a result for: done, failed, retry (queued again) or returned (handed back unworked).",
            "stage", "result");

        private static readonly Histogram Duration = Prometheus.Metrics.CreateHistogram(
            "nunam_job_duration_seconds", "Time from claiming a job to its done or failed result.",
            new HistogramConfiguration
            {
                LabelNames = ["stage"],
                Buckets = [0.1, 0.25, 0.5, 1, 2.5, 5, 10, 20, 40, 80, 160, 320, 640],
            });

        /// <param name="claimedAt">The job's <see cref="EntityBase.LastModified"/> before the result is applied: claiming sets it.</param>
        public static void Settled(IndexJobKind kind, JobOutcome outcome, DateTimeOffset claimedAt)
        {
            var stage = MetricLabels.Of(kind);
            Processed.WithLabels(stage, MetricLabels.Of(outcome)).Inc();
            if (outcome is JobOutcome.Done or JobOutcome.Failed)
            {
                Duration.WithLabels(stage).Observe(Math.Max(0, (DateTimeOffset.UtcNow - claimedAt).TotalSeconds));
            }
        }
    }
}
