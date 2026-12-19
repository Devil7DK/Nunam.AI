using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using Nunam.Core.Management;

namespace Nunam.API.Endpoints
{
    /// <summary>
    /// The machines page: each indexer's status for everyone who can see the machine; its settings,
    /// logs and commands for admins and the machine's owners. Indexers pick up commands and settings
    /// from the database, and only when their own settings allow remote management.
    /// </summary>
    public static class IndexerEndpoints
    {
        // Indexers report every 30 s; three missed reports means it's off or can't reach the server.
        private static readonly TimeSpan OnlineWindow = TimeSpan.FromSeconds(90);
        private const int RecentCommandCount = 20;
        private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(10);
        private const int MaxLogPage = 500;

        public static IEndpointRouteBuilder MapIndexerEndpoints(this IEndpointRouteBuilder app)
        {
            app.MapGet("/api/indexers", ListAsync);
            var indexer = app.MapGroup("/api/machines/{machineId:guid}/indexer");
            indexer.MapGet("/", GetAsync);
            indexer.MapGet("/logs", GetLogsAsync);
            indexer.MapPost("/commands", SendCommandAsync);
            indexer.MapPost("/reparse-skipped", ReparseSkippedAsync)
                .WithSummary("Queues the machine's images without a preview and unrecognized files without content to be parsed again.");
            indexer.MapPut("/settings", SaveSettingsAsync);
            return app;
        }

        private static async Task<List<IndexerListItem>> ListAsync(
            ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var ids = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var isAdmin = user.IsAdmin();
            var userId = user.UserId();
            var online = DateTimeOffset.UtcNow - OnlineWindow;

            var rows = await db.Machines
                .Where(m => ids == null || ids.Contains(m.Id))
                .OrderBy(m => m.Name)
                .Select(m => new
                {
                    m.Id,
                    m.Name,
                    m.Hostname,
                    FileCount = m.Files.Count(),
                    Status = db.IndexerStatus.Where(s => s.MachineId == m.Id)
                        .Select(s => new { s.State, s.ReportedAt, s.Version, s.RemoteManagement })
                        .FirstOrDefault(),
                    Queued = m.Jobs.Count(j => j.Kind == IndexJobKind.Parse && (j.Status == IndexJobStatus.Pending || j.Status == IndexJobStatus.Processing)),
                    Failed = m.Jobs.Count(j => j.Status == IndexJobStatus.Failed),
                    CanManage = isAdmin || m.Access.Any(a => a.UserId == userId && a.Role == MachineAccessRole.Owner),
                })
                .ToListAsync(cancellationToken);

            return [.. rows.Select(r => new IndexerListItem(
                r.Id, r.Name, r.Hostname, r.FileCount,
                r.Status is not null && r.Status.ReportedAt >= online,
                r.Status?.State, r.Status?.ReportedAt, r.Status?.Version, r.Status?.RemoteManagement ?? false,
                r.Queued, r.Failed, r.CanManage))];
        }

        private static async Task<Results<Ok<IndexerDetails>, NotFound>> GetAsync(
            Guid machineId, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (!await CanSeeAsync(user, scope, machineId, cancellationToken)) return TypedResults.NotFound();
            var machine = await db.Machines
                .Where(m => m.Id == machineId)
                .Select(m => new { m.Name, m.Hostname, FileCount = m.Files.Count(), LastIndexedAt = m.Files.Max(f => (DateTimeOffset?)f.IndexedAt) })
                .FirstOrDefaultAsync(cancellationToken);
            if (machine is null) return TypedResults.NotFound();

            var canManage = await scope.CanManageAsync(user, machineId, cancellationToken);
            var status = await db.IndexerStatus.FirstOrDefaultAsync(s => s.MachineId == machineId, cancellationToken);
            var jobs = await db.IndexJobs
                .Where(j => j.MachineId == machineId)
                .GroupBy(j => new { j.Kind, j.Status })
                .Select(g => new JobCount(g.Key.Kind, g.Key.Status, g.Count()))
                .ToListAsync(cancellationToken);
            var rates = await RatesAsync(db, machineId, cancellationToken);

            IndexerSettingsInfo? settings = null;
            List<IndexerCommandInfo>? commands = null;
            if (canManage)
            {
                settings = await db.IndexerSettings
                    .Where(s => s.MachineId == machineId)
                    .Select(s => new { s.Settings, s.Revision, s.UpdatedBy, s.UpdatedAt })
                    .ToListAsync(cancellationToken) is [var row]
                    ? new IndexerSettingsInfo(RemoteIndexerSettings.FromJson(row.Settings), row.Revision, row.UpdatedBy, row.UpdatedAt)
                    : null;
                commands = await db.IndexerCommands
                    .Where(c => c.MachineId == machineId)
                    .OrderByDescending(c => c.Created)
                    .Take(RecentCommandCount)
                    .Select(c => new IndexerCommandInfo(c.Id, c.Kind, c.Status, c.RequestedBy, c.Created, c.CompletedAt, c.Result))
                    .ToListAsync(cancellationToken);
            }

            return TypedResults.Ok(new IndexerDetails(
                machineId, machine.Name, machine.Hostname, machine.FileCount, machine.LastIndexedAt, canManage,
                status is null ? null : ToInfo(status, canManage),
                [.. jobs.OrderBy(j => j.Kind).ThenBy(j => j.Status)],
                rates, settings, commands));
        }

        /// <summary>
        /// Jobs settled per second over the last few minutes, timed from the first one settled in that
        /// window, so a stage that only just started isn't averaged over idle minutes.
        /// </summary>
        private static async Task<List<JobRate>> RatesAsync(NunamDbContext db, Guid machineId, CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            var since = now - RateWindow;
            var settled = await db.IndexJobs
                .Where(j => j.MachineId == machineId && j.LastModified >= since
                    && (j.Status == IndexJobStatus.Done || j.Status == IndexJobStatus.Failed))
                .GroupBy(j => j.Kind)
                .Select(g => new { Kind = g.Key, Count = g.Count(), First = g.Min(j => j.LastModified) })
                .ToListAsync(cancellationToken);
            return [.. settled.Select(s => new JobRate(s.Kind, s.Count / Math.Max(60, (now - s.First).TotalSeconds)))];
        }

        private static async Task<Results<Ok<List<IndexerLogInfo>>, NotFound, ValidationProblem>> GetLogsAsync(
            Guid machineId, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            string? level, DateTimeOffset? before, int? limit, CancellationToken cancellationToken)
        {
            if (!await CanManageVisibleAsync(user, scope, machineId, cancellationToken)) return TypedResults.NotFound();

            var minimum = LogLevel.Information;
            if (level is not null && !EnumNames.TryParse(level, out minimum))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["level"] = ["Use information, warning or error."] });
            }
            var levels = Enum.GetValues<LogLevel>().Where(l => l >= minimum && l != LogLevel.None).ToArray();
            var take = Math.Clamp(limit ?? 200, 1, MaxLogPage);

            return TypedResults.Ok(await db.IndexerLogs
                .Where(l => l.MachineId == machineId && levels.Contains(l.Level) && (before == null || l.At < before))
                .OrderByDescending(l => l.At)
                .Take(take)
                .Select(l => new IndexerLogInfo(l.Id, l.At, l.Level, l.Category, l.Message, l.Exception))
                .ToListAsync(cancellationToken));
        }

        private static async Task<Results<Accepted<IndexerCommandInfo>, NotFound, ValidationProblem, ProblemHttpResult>> SendCommandAsync(
            Guid machineId, SendIndexerCommandRequest request, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            ILogger<MachineScope> logger, CancellationToken cancellationToken)
        {
            if (!await CanManageVisibleAsync(user, scope, machineId, cancellationToken)) return TypedResults.NotFound();
            if (!EnumNames.TryParse<IndexerCommandKind>(request.Kind, out var kind))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Use restart, pause, resume or retryFailed."] });
            }
            if (await RemoteManagementOffAsync(db, machineId, cancellationToken) is { } off) return off;

            var command = new IndexerCommand { MachineId = machineId, Kind = kind, RequestedBy = user.Identity!.Name! };
            db.IndexerCommands.Add(command);
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("{User} sent {Command} to the indexer of machine {MachineId}", user.Identity.Name, kind, machineId);
            return TypedResults.Accepted((string?)null,
                new IndexerCommandInfo(command.Id, command.Kind, command.Status, command.RequestedBy, command.Created, null, null));
        }

        private static readonly string[] PlayableExtensions =
        [
            ".mp4", ".m4v", ".webm", ".ogv", ".mov", ".mkv",
            ".mp3", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wav", ".weba",
        ];

        /// <summary>
        /// A scan skips files that haven't changed, so images left without a preview by an earlier, lower
        /// <c>MaxPreviewMb</c>, text files an older indexer didn't recognize (a <c>Dockerfile</c>), and media
        /// whose format it never sniffed stay that way until queued here. Ones that still can't be read are
        /// skipped again. Media named like a format browsers play is left alone: its name already plays.
        /// </summary>
        private static async Task<Results<Ok<ReparseResult>, NotFound, ProblemHttpResult>> ReparseSkippedAsync(
            Guid machineId, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (!await CanManageVisibleAsync(user, scope, machineId, cancellationToken)) return TypedResults.NotFound();
            if (await RemoteManagementOffAsync(db, machineId, cancellationToken) is { } off) return off;

            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            var queued = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO index_jobs (id, machine_id, path, kind, status, stage, attempts, created, last_modified)
                SELECT gen_random_uuid(), f.machine_id, f.path, 'Parse', 'Pending', 'None', 0, now(), now()
                FROM files f
                WHERE f.machine_id = {machineId}
                  AND ((f.file_type = 'Image' AND f.preview_image IS NULL)
                    OR (f.file_type = 'Other' AND f.content IS NULL)
                    OR (f.file_type IN ('Video', 'Audio') AND f.media_type IS NULL AND NOT (lower(coalesce(f.extension, '')) = ANY({PlayableExtensions}))))
                  AND NOT EXISTS (
                      SELECT 1 FROM index_jobs j
                      WHERE j.machine_id = f.machine_id AND j.path = f.path
                        AND j.kind = 'Parse' AND j.status IN ('Pending', 'Processing'))
                """, cancellationToken);
            return TypedResults.Ok(new ReparseResult(queued));
        }

        private static async Task<Results<Ok<IndexerSettingsInfo>, NotFound, ValidationProblem, ProblemHttpResult>> SaveSettingsAsync(
            Guid machineId, RemoteIndexerSettings request, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            ILogger<MachineScope> logger, CancellationToken cancellationToken)
        {
            if (!await CanManageVisibleAsync(user, scope, machineId, cancellationToken)) return TypedResults.NotFound();

            var settings = Normalize(request);
            if (settings.Validate() is { Count: > 0 } errors) return TypedResults.ValidationProblem(errors);
            if (await RemoteManagementOffAsync(db, machineId, cancellationToken) is { } off) return off;

            var row = await db.IndexerSettings.AsTracking().FirstOrDefaultAsync(s => s.MachineId == machineId, cancellationToken);
            if (row is null)
            {
                row = new IndexerSettings { MachineId = machineId };
                db.IndexerSettings.Add(row);
            }
            row.Settings = settings.ToJson();
            row.Revision++;
            row.UpdatedBy = user.Identity!.Name!;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("{User} changed the indexer settings of machine {MachineId} (revision {Revision})",
                user.Identity.Name, machineId, row.Revision);
            return TypedResults.Ok(new IndexerSettingsInfo(settings, row.Revision, row.UpdatedBy, row.UpdatedAt));
        }

        /// <summary>Trims text and drops blank list entries, which a form produces for an empty line.</summary>
        private static RemoteIndexerSettings Normalize(RemoteIndexerSettings s) => s with
        {
            MachineName = string.IsNullOrWhiteSpace(s.MachineName) ? null : s.MachineName.Trim(),
            WatchPaths = s.WatchPaths?.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().ToArray(),
            ExcludePatterns = s.ExcludePatterns?.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().ToArray(),
            OcrLanguage = string.IsNullOrWhiteSpace(s.OcrLanguage) ? null : s.OcrLanguage.Trim(),
            Parsers = s.Parsers?.ToDictionary(
                p => p.Key.Trim().ToLowerInvariant(),
                p => p.Value.Select(n => n.Trim().ToLowerInvariant()).Where(n => n.Length > 0).Distinct().ToArray()),
            OcrEngine = string.IsNullOrWhiteSpace(s.OcrEngine) ? null : s.OcrEngine.Trim().ToLowerInvariant(),
            PdfRenderer = string.IsNullOrWhiteSpace(s.PdfRenderer) ? null : s.PdfRenderer.Trim().ToLowerInvariant(),
        };

        private static async Task<ProblemHttpResult?> RemoteManagementOffAsync(NunamDbContext db, Guid machineId, CancellationToken cancellationToken) =>
            await db.IndexerStatus.AnyAsync(s => s.MachineId == machineId && s.RemoteManagement, cancellationToken)
                ? null
                : TypedResults.Problem(
                    "This machine doesn't allow remote management. Set Indexer:RemoteManagement to true in its own settings.",
                    statusCode: StatusCodes.Status409Conflict);

        private static async Task<bool> CanSeeAsync(ClaimsPrincipal user, MachineScope scope, Guid machineId, CancellationToken cancellationToken) =>
            await scope.VisibleMachineIdsAsync(user, cancellationToken) is not { } ids || ids.Contains(machineId);

        // Not 403: a machine the user can't see is one they shouldn't learn exists, and one they can
        // see but not manage gets the same answer, so the two can't be told apart.
        private static Task<bool> CanManageVisibleAsync(ClaimsPrincipal user, MachineScope scope, Guid machineId, CancellationToken cancellationToken) =>
            scope.CanManageAsync(user, machineId, cancellationToken);

        private static IndexerStatusInfo ToInfo(IndexerStatus s, bool canManage) => new(
            DateTimeOffset.UtcNow - s.ReportedAt <= OnlineWindow,
            s.ReportedAt, s.ProcessStartedAt, s.StartedAt, s.Version, s.OperatingSystem,
            canManage ? s.ServiceAccount : null,
            s.State, s.RemoteManagement, s.AppliedRevision, s.ScanStartedAt, s.ScanFinishedAt,
            JsonSerializer.Deserialize<List<WatchPathReport>>(s.WatchPaths, RemoteIndexerSettings.Json) ?? [],
            canManage ? JsonSerializer.Deserialize<List<ConfigEntry>>(s.Config, RemoteIndexerSettings.Json) : null);
    }
}
