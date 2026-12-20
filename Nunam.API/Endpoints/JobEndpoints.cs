using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.API.Services;
using Nunam.Core.Data;
using Nunam.Core.Entities;

namespace Nunam.API.Endpoints
{
    /// <summary>
    /// The Jobs page: every stage's queue and how much of the index it has covered, and the actions that
    /// queue, retry or clear its jobs. Parse jobs are read by each machine's indexer, so they follow the
    /// machine's owners and its remote-management switch; the AI worker's stages are for admins.
    /// </summary>
    public static class JobEndpoints
    {
        private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(10);
        private const int RecentFailureCount = 50;

        private static readonly IndexJobKind[] Stages =
        [
            IndexJobKind.Parse, IndexJobKind.Classify, IndexJobKind.Describe,
            IndexJobKind.Embed, IndexJobKind.ImageEmbed, IndexJobKind.Faces,
        ];

        /// <summary>Media named like a format browsers play: its name already plays, so a missing sniffed format isn't a gap.</summary>
        private static readonly string[] PlayableExtensions =
        [
            ".mp4", ".m4v", ".webm", ".ogv", ".mov", ".mkv",
            ".mp3", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wav", ".weba",
        ];

        private enum JobAction { QueueMissing, RedoAll, RetryFailed, ClearWaiting }

        private static readonly Dictionary<string, JobAction> Actions = new(StringComparer.OrdinalIgnoreCase)
        {
            ["queue-missing"] = JobAction.QueueMissing,
            ["redo-all"] = JobAction.RedoAll,
            ["retry-failed"] = JobAction.RetryFailed,
            ["clear-waiting"] = JobAction.ClearWaiting,
        };

        private record MachineAccess(Guid Id, string Name, bool Owner, bool Remote);

        public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder app)
        {
            var jobs = app.MapGroup("/api/jobs");
            jobs.MapGet("/", GetAsync);
            jobs.MapPost("/{kind}/{action}", RunAsync)
                .WithSummary("Runs queue-missing, redo-all, retry-failed or clear-waiting on one stage, for one machine or all of them.");
            return app;
        }

        private static async Task<Results<Ok<JobsOverview>, NotFound, ValidationProblem>> GetAsync(
            Guid? machineId, string? failed, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            FaceWorkerStatus faceWorker, ImageSearch images, CancellationToken cancellationToken)
        {
            IndexJobKind? failedKind = null;
            if (failed is not null)
            {
                if (!EnumNames.TryParse<IndexJobKind>(failed, out var parsed)) return KindProblem("failed");
                failedKind = parsed;
            }

            var machines = await MachinesAsync(user, scope, db, cancellationToken);
            if (machineId is { } only && machines.All(m => m.Id != only)) return TypedResults.NotFound();
            var ids = machineId is { } one ? new[] { one } : [.. machines.Select(m => m.Id)];
            var inScope = machines.Where(m => ids.Contains(m.Id)).ToList();

            var counts = await db.IndexJobs
                .Where(j => ids.Contains(j.MachineId))
                .GroupBy(j => new { j.Kind, j.Status })
                .Select(g => new { g.Key.Kind, g.Key.Status, Count = g.Count() })
                .ToListAsync(cancellationToken);

            var now = DateTimeOffset.UtcNow;
            var since = now - RateWindow;
            var settled = await db.IndexJobs
                .Where(j => ids.Contains(j.MachineId) && j.LastModified >= since
                    && (j.Status == IndexJobStatus.Done || j.Status == IndexJobStatus.Failed))
                .GroupBy(j => j.Kind)
                .Select(g => new { Kind = g.Key, Count = g.Count(), First = g.Min(j => j.LastModified) })
                .ToListAsync(cancellationToken);

            var coverage = await CoverageAsync(db, ids, cancellationToken);

            var safetyOn = await SafetyCheckOnAsync(db, cancellationToken);
            var describing = await db.DescribeProviders.AnyAsync(p => p.Enabled, cancellationToken);
            var facesOn = await db.FaceSettings.AnyAsync(s => s.Enabled, cancellationToken);
            var isAdmin = user.IsAdmin();
            var anyParse = inScope.Any(m => m.Owner && m.Remote);

            var stages = Stages.Select(kind =>
            {
                int Count(IndexJobStatus status) => counts.FirstOrDefault(c => c.Kind == kind && c.Status == status)?.Count ?? 0;
                var rate = settled.FirstOrDefault(s => s.Kind == kind) is { } s ? s.Count / Math.Max(60, (now - s.First).TotalSeconds) : 0;
                var (files, complete) = kind switch
                {
                    IndexJobKind.Parse => (coverage.Files, coverage.Files - coverage.Unread),
                    IndexJobKind.Classify => (coverage.Previews, coverage.Rated),
                    IndexJobKind.Describe => (coverage.Previews, coverage.Described),
                    IndexJobKind.Embed => (coverage.Files, coverage.Embedded),
                    IndexJobKind.ImageEmbed => (coverage.Pictures, coverage.PictureVectors),
                    _ => (coverage.Pictures, coverage.FacesRead),
                };
                var notice = kind switch
                {
                    IndexJobKind.Classify when !safetyOn => "The safety check is off.",
                    IndexJobKind.Describe when !describing => "No describe provider is turned on.",
                    IndexJobKind.Faces when !facesOn => "Faces are off.",
                    IndexJobKind.Faces when faceWorker.Last?.Error is { } error => "The AI worker can't find faces: " + error,
                    IndexJobKind.ImageEmbed when images.Error is { } error => "This server can't read pictures for image search: " + error,
                    _ => null,
                };
                return new JobStage(kind, Count(IndexJobStatus.Pending), Count(IndexJobStatus.Processing), Count(IndexJobStatus.Done),
                    Count(IndexJobStatus.Failed), Math.Round(rate, 3), files, complete, notice,
                    kind == IndexJobKind.Parse ? anyParse : isAdmin);
            }).ToList();

            var failures = await db.IndexJobs
                .Where(j => ids.Contains(j.MachineId) && j.Status == IndexJobStatus.Failed && (failedKind == null || j.Kind == failedKind))
                .OrderByDescending(j => j.LastModified)
                .Take(RecentFailureCount)
                .Select(j => new FailedJob(j.Id, j.Kind, j.Machine.Name, j.Path, j.Stage, j.Error, j.LastModified))
                .ToListAsync(cancellationToken);

            return TypedResults.Ok(new JobsOverview(stages, [.. machines.Select(m => new JobMachine(m.Id, m.Name, m.Owner && m.Remote))], failures));
        }

        private static async Task<Results<Ok<JobActionResult>, NotFound, ValidationProblem, ProblemHttpResult>> RunAsync(
            string kind, string action, JobActionRequest request, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            ILogger<JobActionRequest> logger, CancellationToken cancellationToken)
        {
            if (!EnumNames.TryParse<IndexJobKind>(kind, out var stage) || !Stages.Contains(stage)) return KindProblem("kind");
            if (!Actions.TryGetValue(action, out var what))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["action"] = ["Use queue-missing, redo-all, retry-failed or clear-waiting."],
                });
            }

            var machines = await MachinesAsync(user, scope, db, cancellationToken);
            Guid[] ids;
            List<string> skipped = [];
            if (stage == IndexJobKind.Parse)
            {
                // Not 403: a machine the user can see but not manage answers like one they can't see.
                var owned = machines.Where(m => m.Owner && (request.MachineId == null || m.Id == request.MachineId)).ToList();
                if (owned.Count == 0) return TypedResults.NotFound();
                ids = [.. owned.Where(m => m.Remote).Select(m => m.Id)];
                skipped = [.. owned.Where(m => !m.Remote).Select(m => m.Name)];
                if (ids.Length == 0) return RemoteManagementOff();
            }
            else
            {
                if (!user.IsAdmin()) return TypedResults.Problem("Only admins can change the AI worker's jobs.", statusCode: StatusCodes.Status403Forbidden);
                if (request.MachineId is { } only && machines.All(m => m.Id != only)) return TypedResults.NotFound();
                ids = request.MachineId is { } one ? [one] : [.. machines.Select(m => m.Id)];
            }

            if (what is JobAction.QueueMissing or JobAction.RedoAll)
            {
                if (stage == IndexJobKind.Classify && !await SafetyCheckOnAsync(db, cancellationToken))
                {
                    return Refused("Turn the safety check on first.");
                }
                if (stage == IndexJobKind.Faces && !await db.FaceSettings.AnyAsync(s => s.Enabled, cancellationToken))
                {
                    return Refused("Turn faces on first.");
                }
            }

            // One statement over every file; a large index needs longer than the default 30 s.
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            var affected = what switch
            {
                JobAction.QueueMissing or JobAction.RedoAll => await QueueAsync(db, stage, ids, what == JobAction.RedoAll, cancellationToken),
                JobAction.RetryFailed => await RetryFailedAsync(db, stage, ids, cancellationToken),
                _ => await db.IndexJobs
                    .Where(j => j.Kind == stage && j.Status == IndexJobStatus.Pending && ids.Contains(j.MachineId))
                    .ExecuteDeleteAsync(cancellationToken),
            };

            logger.LogInformation("{User} ran {Action} on {Kind} jobs for {Machines} machine(s): {Affected} job(s)",
                user.Identity!.Name, what, stage, ids.Length, affected);
            return TypedResults.Ok(new JobActionResult(affected, skipped));
        }

        /// <summary>
        /// Queues a job for each file the stage applies to, or only the ones without its result, skipping
        /// files that already have one waiting. An unrated image queued for describing is rated first
        /// while the safety check is on, as a newly indexed one is.
        /// </summary>
        private static async Task<int> QueueAsync(NunamDbContext db, IndexJobKind kind, Guid[] machineIds, bool all, CancellationToken cancellationToken)
        {
            var name = kind.ToString();
            var rateFirst = kind == IndexJobKind.Describe && await SafetyCheckOnAsync(db, cancellationToken);
            var (applies, missing, waiting) = kind switch
            {
                IndexJobKind.Parse => ("TRUE",
                    """
                    ((f.file_type = 'Image' AND f.preview_image IS NULL)
                      OR (f.file_type = 'Other' AND f.content IS NULL)
                      OR (f.file_type IN ('Video', 'Audio') AND f.media_type IS NULL AND NOT (lower(coalesce(f.extension, '')) = ANY(@playable))))
                    """,
                    "j.kind = 'Parse'"),
                IndexJobKind.Classify => ("f.preview_image IS NOT NULL", "f.safety IS NULL",
                    all ? "j.kind = 'Classify'" : "j.kind IN ('Classify', 'Describe')"),
                IndexJobKind.Describe => ("f.preview_image IS NOT NULL", "f.description IS NULL",
                    "(j.kind = 'Describe' OR (j.kind = 'Classify' AND j.follow_up = 'Describe'))"),
                IndexJobKind.Embed => ("TRUE", "f.embedding IS NULL",
                    "(j.kind IN ('Embed', 'Describe') OR (j.kind = 'Classify' AND j.follow_up IS NOT NULL))"),
                IndexJobKind.ImageEmbed => ("f.preview_image IS NOT NULL AND f.file_type IN ('Image', 'Video')", "f.image_embedding IS NULL",
                    "j.kind = 'ImageEmbed'"),
                _ => ("f.preview_image IS NOT NULL AND f.file_type IN ('Image', 'Video')", "f.faces_scanned_at IS NULL",
                    "j.kind = 'Faces'"),
            };

            var sql = $"""
                INSERT INTO index_jobs (id, machine_id, path, kind, status, stage, attempts, created, last_modified, follow_up)
                SELECT gen_random_uuid(), f.machine_id, f.path,
                       CASE WHEN @rate_first AND f.safety IS NULL THEN 'Classify' ELSE @kind END,
                       'Pending', 'None', 0, now(), now(),
                       CASE WHEN @rate_first AND f.safety IS NULL THEN @kind END
                FROM files f
                WHERE f.machine_id = ANY(@machines)
                  AND {applies}
                  AND (@all OR {missing})
                  AND NOT EXISTS (
                      SELECT 1 FROM index_jobs j
                      WHERE j.machine_id = f.machine_id AND j.path = f.path
                        AND j.status IN ('Pending', 'Processing') AND {waiting})
                """;
            return await db.Database.ExecuteSqlRawAsync(sql,
            [
                new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = name },
                new NpgsqlParameter("rate_first", NpgsqlDbType.Boolean) { Value = rateFirst },
                new NpgsqlParameter("machines", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = machineIds },
                new NpgsqlParameter("all", NpgsqlDbType.Boolean) { Value = all },
                new NpgsqlParameter("playable", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = PlayableExtensions },
            ], cancellationToken);
        }

        /// <summary>
        /// Puts failed jobs back in the queue, except ones a later job for the same file and stage has
        /// replaced. A follow-up was queued when the job failed, so it isn't queued twice.
        /// </summary>
        private static Task<int> RetryFailedAsync(NunamDbContext db, IndexJobKind kind, Guid[] machineIds, CancellationToken cancellationToken) =>
            db.Database.ExecuteSqlRawAsync("""
                UPDATE index_jobs j
                SET status = 'Pending', attempts = 0, error = NULL, follow_up = NULL, last_modified = now()
                WHERE j.kind = @kind AND j.status = 'Failed' AND j.machine_id = ANY(@machines)
                  AND NOT EXISTS (
                      SELECT 1 FROM index_jobs n
                      WHERE n.machine_id = j.machine_id AND n.path = j.path AND n.kind = j.kind AND n.created > j.created)
                """,
            [
                new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = kind.ToString() },
                new NpgsqlParameter("machines", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = machineIds },
            ], cancellationToken);

        private static async Task<CoverageRow> CoverageAsync(NunamDbContext db, Guid[] machineIds, CancellationToken cancellationToken)
        {
            var rows = await db.Database.SqlQueryRaw<CoverageRow>("""
                SELECT
                    count(*)::int AS files,
                    count(*) FILTER (WHERE (f.file_type = 'Image' AND f.preview_image IS NULL)
                        OR (f.file_type = 'Other' AND f.content IS NULL)
                        OR (f.file_type IN ('Video', 'Audio') AND f.media_type IS NULL
                            AND NOT (lower(coalesce(f.extension, '')) = ANY(@playable))))::int AS unread,
                    count(*) FILTER (WHERE f.preview_image IS NOT NULL)::int AS previews,
                    count(*) FILTER (WHERE f.preview_image IS NOT NULL AND f.safety IS NOT NULL)::int AS rated,
                    count(*) FILTER (WHERE f.preview_image IS NOT NULL AND f.description IS NOT NULL)::int AS described,
                    count(*) FILTER (WHERE f.embedding IS NOT NULL)::int AS embedded,
                    count(*) FILTER (WHERE f.preview_image IS NOT NULL AND f.file_type IN ('Image', 'Video'))::int AS pictures,
                    count(*) FILTER (WHERE f.preview_image IS NOT NULL AND f.file_type IN ('Image', 'Video')
                        AND f.image_embedding IS NOT NULL)::int AS picture_vectors,
                    count(*) FILTER (WHERE f.preview_image IS NOT NULL AND f.file_type IN ('Image', 'Video')
                        AND f.faces_scanned_at IS NOT NULL)::int AS faces_read
                FROM files f
                WHERE f.machine_id = ANY(@machines)
                """,
                new NpgsqlParameter("machines", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = machineIds },
                new NpgsqlParameter("playable", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = PlayableExtensions })
                .ToListAsync(cancellationToken);
            return rows[0];
        }

        /// <summary>The machines the user can see, whether they own each, and whether it allows remote management.</summary>
        private static async Task<List<MachineAccess>> MachinesAsync(ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var ids = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var isAdmin = user.IsAdmin();
            var userId = user.UserId();
            return await db.Machines
                .Where(m => ids == null || ids.Contains(m.Id))
                .OrderBy(m => m.Name)
                .Select(m => new MachineAccess(m.Id, m.Name,
                    isAdmin || m.Access.Any(a => a.UserId == userId && a.Role == MachineAccessRole.Owner),
                    db.IndexerStatus.Any(s => s.MachineId == m.Id && s.RemoteManagement)))
                .ToListAsync(cancellationToken);
        }

        /// <summary>No settings row means the defaults, which the AI worker runs: the built-in classifier.</summary>
        private static async Task<bool> SafetyCheckOnAsync(NunamDbContext db, CancellationToken cancellationToken) =>
            (await db.SafetyCheckSettings.FirstOrDefaultAsync(cancellationToken) ?? new SafetyCheckSettings()).Mode != SafetyCheckMode.Off;

        private static ProblemHttpResult RemoteManagementOff() => TypedResults.Problem(
            "This machine doesn't allow remote management. Set Indexer:RemoteManagement to true in its own settings.",
            statusCode: StatusCodes.Status409Conflict);

        private static ProblemHttpResult Refused(string message) => TypedResults.Problem(message, statusCode: StatusCodes.Status409Conflict);

        private static ValidationProblem KindProblem(string field) => TypedResults.ValidationProblem(
            new Dictionary<string, string[]> { [field] = ["Use parse, classify, describe, embed, imageEmbed or faces."] });

        private class CoverageRow
        {
            public int Files { get; set; }
            public int Unread { get; set; }
            public int Previews { get; set; }
            public int Rated { get; set; }
            public int Described { get; set; }
            public int Embedded { get; set; }
            public int Pictures { get; set; }
            public int PictureVectors { get; set; }
            public int FacesRead { get; set; }
        }
    }
}
