using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using Prometheus;

namespace Nunam.API.Metrics
{
    /// <summary>
    /// Gauges read from the database when Prometheus scrapes, at most every <see cref="QueueInterval"/> for
    /// the queue and indexers and every <see cref="SizeInterval"/> for the heavier file and table counts.
    /// </summary>
    public sealed class IndexStats(IServiceScopeFactory scopes, ILogger<IndexStats> logger)
    {
        private static readonly TimeSpan QueueInterval = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan SizeInterval = TimeSpan.FromMinutes(5);

        private static readonly Gauge Jobs = Gauge("nunam_jobs", "Jobs in the queue by stage and state. Done jobs are kept for a week.", "stage", "state");
        private static readonly Gauge OldestPending = Gauge("nunam_oldest_pending_job_age_seconds",
            "Time the longest-waiting pending job has waited since it was queued or handed back, per stage and machine.", "stage", "machine");
        private static readonly Gauge OldestProcessing = Gauge("nunam_oldest_processing_job_age_seconds",
            "Time since the oldest job still processing was claimed, per stage. Stale jobs go back to the queue after 30 minutes.", "stage");
        private static readonly Gauge IndexerLastSeen = Gauge("nunam_indexer_last_seen_timestamp_seconds", "When the machine's indexer last called the API.", "machine");
        private static readonly Gauge IndexerLastScan = Gauge("nunam_indexer_last_scan_finished_timestamp_seconds", "When the machine's indexer last finished a full scan.", "machine");
        private static readonly Gauge IndexerInfo = Gauge("nunam_indexer_info", "The indexer version and state each machine last reported; always 1.", "machine", "version", "state");
        private static readonly Gauge Files = Gauge("nunam_files", "Indexed files per machine and file type.", "machine", "type");
        private static readonly Gauge FileBytes = Gauge("nunam_file_bytes", "Size of the indexed files per machine and file type.", "machine", "type");
        private static readonly Gauge Described = Gauge("nunam_files_described", "Indexed files with a description, per machine.", "machine");
        private static readonly Gauge Embedded = Gauge("nunam_files_embedded", "Indexed files with a text embedding, per machine.", "machine");
        private static readonly Gauge DatabaseBytes = Gauge("nunam_db_size_bytes", "Size of the Nunam database on disk.");
        private static readonly Gauge TableRows = Gauge("nunam_db_table_rows_estimate", "Rows per table, as Postgres last estimated them.", "table");
        private static readonly Gauge TableBytes = Gauge("nunam_db_table_size_bytes", "Size of each table with its indexes and TOAST data.", "table");
        private static readonly Gauge LastRefresh = Gauge("nunam_stats_last_refresh_timestamp_seconds", "When these database gauges were last read, per group.", "group");
        private static readonly Counter RefreshErrors = Prometheus.Metrics.CreateCounter(
            "nunam_stats_refresh_errors_total", "Reads of the database gauges that failed, per group.", "group");
        private static readonly Histogram RefreshDuration = Prometheus.Metrics.CreateHistogram(
            "nunam_stats_refresh_duration_seconds", "Time reading the database gauges took, per group.",
            new HistogramConfiguration { LabelNames = ["group"], Buckets = [0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10] });

        private readonly SemaphoreSlim _gate = new(1, 1);
        private DateTimeOffset _queueReadAt = DateTimeOffset.MinValue;
        private DateTimeOffset _sizesReadAt = DateTimeOffset.MinValue;

        public void Register() => Prometheus.Metrics.DefaultRegistry.AddBeforeCollectCallback(RefreshAsync);

        private async Task RefreshAsync(CancellationToken cancellationToken)
        {
            // A scrape that arrives during a read waits for it rather than starting another.
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<NunamDbContext>();
                if (DateTimeOffset.UtcNow - _queueReadAt >= QueueInterval && await ReadAsync("queue", () => ReadQueueAsync(db, cancellationToken)))
                {
                    _queueReadAt = DateTimeOffset.UtcNow;
                }
                if (DateTimeOffset.UtcNow - _sizesReadAt >= SizeInterval && await ReadAsync("sizes", () => ReadSizesAsync(db, cancellationToken)))
                {
                    _sizesReadAt = DateTimeOffset.UtcNow;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>A failed read keeps the last values and is tried again on the next scrape; the scrape itself still answers.</summary>
        private async Task<bool> ReadAsync(string group, Func<Task> read)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                await read();
                LastRefresh.WithLabels(group).SetToCurrentTimeUtc();
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RefreshErrors.WithLabels(group).Inc();
                logger.LogWarning(ex, "Could not read the {Group} metrics from the database", group);
                return false;
            }
            finally
            {
                RefreshDuration.WithLabels(group).Observe(Stopwatch.GetElapsedTime(start).TotalSeconds);
            }
        }

        private static async Task ReadQueueAsync(NunamDbContext db, CancellationToken cancellationToken)
        {
            var counts = await db.Database.SqlQueryRaw<JobCountRow>(
                "SELECT kind, status, count(*)::int AS count FROM index_jobs GROUP BY kind, status").ToListAsync(cancellationToken);
            var byKey = counts.ToDictionary(c => (c.Kind, c.Status), c => c.Count);
            // Every stage and state, zeros included, so a rate over them never starts from a missing series.
            MetricLabels.Replace(Jobs,
                from kind in Enum.GetValues<IndexJobKind>()
                from status in Enum.GetValues<IndexJobStatus>()
                select (new[] { MetricLabels.Of(kind), MetricLabels.Of(status) },
                    (double)byKey.GetValueOrDefault((kind.ToString(), status.ToString()))));

            var pending = await db.Database.SqlQueryRaw<AgeRow>("""
                SELECT j.kind, m.name AS machine, extract(epoch FROM now() - min(j.last_modified))::float8 AS age_seconds
                FROM index_jobs j JOIN machines m ON m.id = j.machine_id
                WHERE j.status = 'Pending'
                GROUP BY j.kind, m.name
                """).ToListAsync(cancellationToken);
            MetricLabels.Replace(OldestPending, pending.Select(r => (new[] { Label<IndexJobKind>(r.Kind), r.Machine }, r.AgeSeconds)));

            var processing = await db.Database.SqlQueryRaw<AgeRow>("""
                SELECT kind, '' AS machine, extract(epoch FROM now() - min(last_modified))::float8 AS age_seconds
                FROM index_jobs WHERE status = 'Processing' GROUP BY kind
                """).ToListAsync(cancellationToken);
            MetricLabels.Replace(OldestProcessing, processing.Select(r => (new[] { Label<IndexJobKind>(r.Kind) }, r.AgeSeconds)));

            var indexers = await db.Database.SqlQueryRaw<IndexerRow>("""
                SELECT m.name AS machine, m.last_seen, s.version, s.state, s.scan_finished_at
                FROM machines m LEFT JOIN indexer_status s ON s.machine_id = m.id
                """).ToListAsync(cancellationToken);
            MetricLabels.Replace(IndexerLastSeen, indexers.Where(i => i.LastSeen is not null)
                .Select(i => (new[] { i.Machine }, (double)i.LastSeen!.Value.ToUnixTimeSeconds())));
            MetricLabels.Replace(IndexerLastScan, indexers.Where(i => i.ScanFinishedAt is not null)
                .Select(i => (new[] { i.Machine }, (double)i.ScanFinishedAt!.Value.ToUnixTimeSeconds())));
            MetricLabels.Replace(IndexerInfo, indexers.Where(i => i.Version is not null)
                .Select(i => (new[] { i.Machine, i.Version!, i.State is null ? "" : Label<IndexerState>(i.State) }, 1d)));
        }

        private static async Task ReadSizesAsync(NunamDbContext db, CancellationToken cancellationToken)
        {
            var files = await db.Database.SqlQueryRaw<FileRow>("""
                SELECT m.name AS machine, f.file_type, count(*)::int AS files, coalesce(sum(f.size_bytes), 0)::bigint AS bytes,
                       count(*) FILTER (WHERE f.description IS NOT NULL)::int AS described,
                       count(*) FILTER (WHERE f.embedding IS NOT NULL)::int AS embedded
                FROM files f JOIN machines m ON m.id = f.machine_id
                GROUP BY m.name, f.file_type
                """).ToListAsync(cancellationToken);
            MetricLabels.Replace(Files, files.Select(f => (new[] { f.Machine, Label<FileType>(f.FileType) }, (double)f.Files)));
            MetricLabels.Replace(FileBytes, files.Select(f => (new[] { f.Machine, Label<FileType>(f.FileType) }, (double)f.Bytes)));
            MetricLabels.Replace(Described, files.GroupBy(f => f.Machine).Select(g => (new[] { g.Key }, (double)g.Sum(f => f.Described))));
            MetricLabels.Replace(Embedded, files.GroupBy(f => f.Machine).Select(g => (new[] { g.Key }, (double)g.Sum(f => f.Embedded))));

            var size = await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").ToListAsync(cancellationToken);
            DatabaseBytes.Set(size.Single());

            var tables = await db.Database.SqlQueryRaw<TableRow>("""
                SELECT c.relname AS name, greatest(c.reltuples, 0)::bigint AS rows, pg_total_relation_size(c.oid) AS bytes
                FROM pg_class c
                WHERE c.relkind = 'r' AND c.relnamespace = 'public'::regnamespace AND c.relname <> '__EFMigrationsHistory'
                """).ToListAsync(cancellationToken);
            MetricLabels.Replace(TableRows, tables.Select(t => (new[] { t.Name }, (double)t.Rows)));
            MetricLabels.Replace(TableBytes, tables.Select(t => (new[] { t.Name }, (double)t.Bytes)));
        }

        private static Gauge Gauge(string name, string help, params string[] labels) =>
            Prometheus.Metrics.CreateGauge(name, help, labels);

        /// <summary>Enums are stored by name; an unknown one, from a newer schema, is passed through as it is.</summary>
        private static string Label<T>(string stored) where T : struct, Enum =>
            Enum.TryParse<T>(stored, out var value) ? MetricLabels.Of(value) : stored;

        private sealed class JobCountRow
        {
            public string Kind { get; set; } = default!;
            public string Status { get; set; } = default!;
            public int Count { get; set; }
        }

        private sealed class AgeRow
        {
            public string Kind { get; set; } = default!;
            public string Machine { get; set; } = default!;
            public double AgeSeconds { get; set; }
        }

        private sealed class IndexerRow
        {
            public string Machine { get; set; } = default!;
            public DateTimeOffset? LastSeen { get; set; }
            public string? Version { get; set; }
            public string? State { get; set; }
            public DateTimeOffset? ScanFinishedAt { get; set; }
        }

        private sealed class FileRow
        {
            public string Machine { get; set; } = default!;
            public string FileType { get; set; } = default!;
            public int Files { get; set; }
            public long Bytes { get; set; }
            public int Described { get; set; }
            public int Embedded { get; set; }
        }

        private sealed class TableRow
        {
            public string Name { get; set; } = default!;
            public long Rows { get; set; }
            public long Bytes { get; set; }
        }
    }
}
