using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nunam.API.Auth;
using Nunam.API.Metrics;
using Nunam.API.Services;
using Nunam.Core.Agents;
using Nunam.Core.AI;
using Nunam.Core.AI.Images;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using Nunam.Core.Jobs;
using Npgsql;
using Pgvector;

namespace Nunam.API.Endpoints
{
    /// <summary>The AI worker's queue: Describe and Embed jobs for every machine.</summary>
    public static class AgentWorkerEndpoints
    {
        public static IEndpointRouteBuilder MapAgentWorkerEndpoints(this IEndpointRouteBuilder app)
        {
            var worker = app.MapGroup("/api/agent/worker").RequireAuthorization(Policies.AIWorker);
            worker.MapPost("/jobs/claim", ClaimAsync);
            worker.MapPost("/jobs/results", CompleteAsync);
            worker.MapPost("/jobs/recover", RecoverAsync);
            worker.MapGet("/describe-providers", DescribeProvidersAsync);
            worker.MapPost("/describe-providers/{id:guid}/status", ProviderStatusAsync);
            worker.MapGet("/safety-check", SafetyCheckAsync);
            worker.MapPost("/faces/status", FaceStatus);
            return app;
        }

        private static bool IsWorkerKind(IndexJobKind kind) =>
            kind is IndexJobKind.Describe or IndexJobKind.Embed or IndexJobKind.Classify or IndexJobKind.Faces or IndexJobKind.ImageEmbed;

        /// <summary>
        /// Claims jobs with what the worker needs from each file: the preview to describe or rate, or the
        /// text to embed. A job whose file is gone fails here.
        /// </summary>
        private static async Task<Results<Ok<List<WorkerJob>>, ValidationProblem>> ClaimAsync(
            WorkerClaimRequest request, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (!IsWorkerKind(request.Kind)) return KindProblem();

            var describe = request.Kind is IndexJobKind.Describe or IndexJobKind.Classify;
            var needsPreview = describe || request.Kind is IndexJobKind.Faces or IndexJobKind.ImageEmbed;
            var contentLimit = Math.Clamp(request.ContentCharLimit, 0, 100_000);
            List<IndexJob> jobs;
            if (describe && request.ProviderId is { } providerId)
            {
                var wanted = request.Before is { } ids ? [providerId, .. ids] : new[] { providerId };
                var providers = await db.DescribeProviders.Where(p => wanted.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
                if (!providers.TryGetValue(providerId, out var provider)) return TypedResults.Ok(new List<WorkerJob>());
                var before = (request.Before ?? []).Where(providers.ContainsKey).Select(id => providers[id]).ToList();
                jobs = await ClaimDescribeForAsync(db, provider, before, request.SafetyCheck, cancellationToken);
            }
            else if (request.Kind == IndexJobKind.Classify)
            {
                jobs = await ClaimClassifyAsync(db, Math.Clamp(request.BatchSize, 1, 32), cancellationToken);
            }
            else
            {
                jobs = await new JobQueue(db).ClaimAsync(request.Kind, Math.Clamp(request.BatchSize, 1, 256), cancellationToken: cancellationToken);
            }

            var claimed = new List<WorkerJob>(jobs.Count);
            var missing = new List<Guid>();
            foreach (var job in jobs)
            {
                var file = await db.Files
                    .Where(f => f.MachineId == job.MachineId && f.Path == job.Path)
                    .Select(f => new
                    {
                        f.FileName,
                        f.Extension,
                        f.Description,
                        Content = needsPreview || f.Content == null ? null : f.Content.Substring(0, contentLimit),
                        PreviewImage = needsPreview ? f.PreviewImage : null,
                        f.Safety,
                        f.SafetySource,
                    })
                    .FirstOrDefaultAsync(cancellationToken);
                if (file is null)
                {
                    missing.Add(job.Id);
                    continue;
                }
                claimed.Add(new WorkerJob(job.Id, job.Attempts, job.Path, file.FileName, file.Extension,
                    file.Description, file.Content, file.PreviewImage, file.Safety, file.SafetySource));
            }

            if (missing.Count > 0)
            {
                await db.IndexJobs.Where(j => missing.Contains(j.Id))
                    .ExecuteUpdateAsync(j => j
                        .SetProperty(x => x.Status, IndexJobStatus.Failed)
                        .SetProperty(x => x.Error, "No matching IndexedFile for this job.")
                        .SetProperty(x => x.LastModified, DateTimeOffset.UtcNow), CancellationToken.None);
            }
            return TypedResults.Ok(claimed);
        }

        /// <summary>
        /// Claims Classify jobs, those a Describe job waits on first. The backfill of images indexed
        /// before goes one at a time while anything waits to be described, so it never holds up
        /// describing on a shared GPU, yet still moves when the waiting jobs are ones no provider takes.
        /// </summary>
        private static Task<List<IndexJob>> ClaimClassifyAsync(NunamDbContext db, int batchSize, CancellationToken cancellationToken) =>
            db.IndexJobs
                .FromSqlInterpolated($"""
                    UPDATE index_jobs
                    SET status = 'Processing', last_modified = now(), attempts = attempts + 1
                    WHERE id IN (
                        SELECT id FROM index_jobs
                        WHERE kind = 'Classify' AND status = 'Pending'
                        ORDER BY follow_up IS NULL, created
                        LIMIT CASE WHEN EXISTS (SELECT 1 FROM index_jobs d WHERE d.kind = 'Describe' AND d.status = 'Pending')
                                        AND NOT EXISTS (SELECT 1 FROM index_jobs c WHERE c.kind = 'Classify' AND c.status = 'Pending' AND c.follow_up IS NOT NULL)
                                   THEN 1 ELSE {batchSize} END
                        FOR UPDATE SKIP LOCKED
                    )
                    RETURNING *
                    """)
                .ToListAsync(cancellationToken);

        /// <summary>
        /// Claims the oldest Describe job this provider may take: its file matches the provider's
        /// patterns, and its rating is within the provider's limit, or the worker can rate it first.
        /// With <paramref name="before"/>, only a job none of those providers may take, so a provider
        /// waiting its turn still gets the images the ones ahead of it must not see. A job whose file
        /// is gone is claimable by anyone, so it gets failed.
        /// </summary>
        private static Task<List<IndexJob>> ClaimDescribeForAsync(
            NunamDbContext db, DescribeProvider provider, IReadOnlyList<DescribeProvider> before, SafetyCheckMode safetyCheck,
            CancellationToken cancellationToken)
        {
            var parameters = new List<NpgsqlParameter>
            {
                new("can_check", safetyCheck != SafetyCheckMode.Off),
                new("can_check_vision", safetyCheck == SafetyCheckMode.Vision),
            };
            var condition = MayTake(provider, "p0", parameters);
            for (var i = 0; i < before.Count; i++)
            {
                condition += $" AND NOT {MayTake(before[i], $"p{i + 1}", parameters)}";
            }

            // Only parameter names are spliced in; every value is a parameter.
            var sql = $"""
                    UPDATE index_jobs
                    SET status = 'Processing', last_modified = now(), attempts = attempts + 1
                    WHERE id IN (
                        SELECT j.id FROM index_jobs j
                        LEFT JOIN files f ON f.machine_id = j.machine_id AND f.path = j.path
                        WHERE j.kind = 'Describe' AND j.status = 'Pending'
                          AND (f.id IS NULL OR ({condition}))
                        ORDER BY j.created
                        LIMIT 1
                        FOR UPDATE OF j SKIP LOCKED
                    )
                    RETURNING *
                    """;
            return db.IndexJobs.FromSqlRaw(sql, [.. parameters]).ToListAsync(cancellationToken);
        }

        /// <summary>
        /// SQL that is true for a job (<c>j</c>, its file <c>f</c>) the provider may take, by its
        /// patterns (<see cref="ProviderPathRules"/>) and safety limit, with its values added to
        /// <paramref name="parameters"/> under <paramref name="prefix"/>.
        /// </summary>
        private static string MayTake(DescribeProvider provider, string prefix, List<NpgsqlParameter> parameters)
        {
            string[] Like(IEnumerable<string> patterns, bool glob) =>
                [.. patterns.Where(p => !string.IsNullOrWhiteSpace(p) && ProviderPathRules.IsGlob(p) == glob).Select(ProviderPathRules.ToLike)];
            string Add(string name, object value)
            {
                parameters.Add(new NpgsqlParameter($"{prefix}_{name}", value));
                return $"@{prefix}_{name}";
            }

            var conditions = new List<string>();
            if (Like(provider.ExcludePatterns, glob: false) is { Length: > 0 } excludePath)
            {
                conditions.Add($@"NOT EXISTS (SELECT 1 FROM unnest({Add("exclude_path", excludePath)}::text[]) p WHERE replace(j.path, '', '/') ILIKE p)");
            }
            if (Like(provider.ExcludePatterns, glob: true) is { Length: > 0 } excludeName)
            {
                conditions.Add($"NOT EXISTS (SELECT 1 FROM unnest({Add("exclude_name", excludeName)}::text[]) p WHERE f.file_name ILIKE p)");
            }
            var includePath = Like(provider.IncludePatterns, glob: false);
            var includeName = Like(provider.IncludePatterns, glob: true);
            if (includePath.Length + includeName.Length > 0)
            {
                conditions.Add($@"(EXISTS (SELECT 1 FROM unnest({Add("include_path", includePath)}::text[]) p WHERE replace(j.path, '', '/') ILIKE p)
                    OR EXISTS (SELECT 1 FROM unnest({Add("include_name", includeName)}::text[]) p WHERE f.file_name ILIKE p))");
            }
            if (provider.MaxSafety is { } max)
            {
                string[] allowed = [.. Enum.GetValues<ImageSafety>().Where(s => s <= max).Select(s => s.ToString())];
                // Unrated images, or ones the local classifier rated when this provider wants the vision
                // model's rating, are claimable when the worker can rate them first.
                conditions.Add(provider.RequireVisionCheck
                    ? $"((f.safety = ANY({Add("allowed", allowed)}::text[]) AND f.safety_source = 'Vision') OR (@can_check AND f.safety IS NULL) OR (@can_check_vision AND f.safety_source IS DISTINCT FROM 'Vision'))"
                    : $"(f.safety = ANY({Add("allowed", allowed)}::text[]) OR (@can_check AND f.safety IS NULL))");
            }
            return conditions.Count == 0 ? "TRUE" : "(" + string.Join(" AND ", conditions) + ")";
        }

        /// <summary>
        /// Stores what the worker produced and settles its jobs. Results for jobs that are no longer
        /// <c>Processing</c> (stale recovery took them back) are dropped.
        /// </summary>
        private static async Task<Results<NoContent, ValidationProblem>> CompleteAsync(
            List<WorkerJobResult> results, NunamDbContext db, IOptions<AIOptions> ai, FaceGrouping faceGrouping,
            CancellationToken cancellationToken)
        {
            var providerIds = results
                .SelectMany(r => (r.EmptyAttempts ?? []).Append(r.Usage))
                .OfType<DescribeUsageReport>()
                .Select(u => u.ProviderId).Distinct().ToList();
            var providers = await db.DescribeProviders.AsTracking()
                .Where(p => providerIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, cancellationToken);

            var ids = results.Select(r => r.Id).ToList();
            var jobs = await db.IndexJobs.AsTracking()
                .Where(j => ids.Contains(j.Id) && j.Status == IndexJobStatus.Processing
                    && (j.Kind == IndexJobKind.Describe || j.Kind == IndexJobKind.Embed || j.Kind == IndexJobKind.Classify
                        || j.Kind == IndexJobKind.Faces || j.Kind == IndexJobKind.ImageEmbed))
                .ToDictionaryAsync(j => j.Id, cancellationToken);
            var queue = new JobQueue(db);
            var newFaces = new List<Face>();
            var dimensions = ai.Value.EmbeddingDimensions;

            foreach (var result in results)
            {
                if (!jobs.TryGetValue(result.Id, out var job)) continue;
                JobMetrics.Settled(job.Kind, result.Outcome, job.LastModified);

                switch (result.Outcome)
                {
                    case JobOutcome.Done:
                        var file = await db.Files.AsTracking()
                            .FirstOrDefaultAsync(f => f.MachineId == job.MachineId && f.Path == job.Path, cancellationToken);
                        if (file is null)
                        {
                            Fail(job, "No matching IndexedFile for this job.");
                            break;
                        }
                        if (job.Kind == IndexJobKind.Describe)
                        {
                            var provider = result.Usage is { } used ? providers.GetValueOrDefault(used.ProviderId) : null;
                            file.Description = result.Description;
                            file.DescriptionModel = provider?.Model;
                            file.DescriptionProvider = provider?.Name;
                            file.DescribedAt = DateTimeOffset.UtcNow;
                        }
                        else if (job.Kind == IndexJobKind.Classify)
                        {
                            if (result.Safety is null)
                            {
                                Fail(job, "The worker sent no rating.");
                                break;
                            }
                        }
                        else if (job.Kind == IndexJobKind.Faces)
                        {
                            if (result.Faces is not { } found)
                            {
                                Fail(job, "The worker sent no faces.");
                                break;
                            }
                            newFaces.AddRange(await faceGrouping.ReplaceAsync(file, found, cancellationToken));
                        }
                        else if (job.Kind == IndexJobKind.ImageEmbed)
                        {
                            if (result.Embedding is not { Length: ImageModel.Dimensions } picture)
                            {
                                Fail(job, $"The image vector has {result.Embedding?.Length ?? 0} dimensions; the index holds {ImageModel.Dimensions}.");
                                break;
                            }
                            file.ImageEmbedding = new Vector(picture);
                        }
                        else if (result.Embedding is { } vector && vector.Length == dimensions)
                        {
                            file.Embedding = new Vector(vector);
                        }
                        else
                        {
                            Fail(job, $"The embedding has {result.Embedding?.Length ?? 0} dimensions; the index holds {dimensions}.");
                            break;
                        }
                        job.Status = IndexJobStatus.Done;
                        job.Stage = job.Kind switch
                        {
                            IndexJobKind.Describe => IndexJobStage.Describe,
                            IndexJobKind.Classify => IndexJobStage.Classify,
                            IndexJobKind.Faces => IndexJobStage.Faces,
                            IndexJobKind.ImageEmbed => IndexJobStage.ImageEmbed,
                            _ => IndexJobStage.Embed,
                        };
                        job.Error = null;
                        break;
                    case JobOutcome.Failed:
                        Fail(job, result.Error ?? "Failed.");
                        break;
                    case JobOutcome.Retry:
                        job.Status = IndexJobStatus.Pending;
                        break;
                    case JobOutcome.Returned:
                        job.ReturnToQueue();
                        break;
                }

                if (result.Safety is { } verdict && job.Kind is IndexJobKind.Describe or IndexJobKind.Classify)
                {
                    var rated = await db.Files.AsTracking()
                        .FirstOrDefaultAsync(f => f.MachineId == job.MachineId && f.Path == job.Path, cancellationToken);
                    if (rated is not null)
                    {
                        rated.Safety = verdict.Safety;
                        rated.SafetySource = verdict.Source;
                        rated.SafetyScore = verdict.Score;
                    }
                }

                if (result.QueueEmbed && job.Kind == IndexJobKind.Describe) queue.Enqueue(job.MachineId, job.Path, IndexJobKind.Embed);
                // Settled either way: an image that couldn't be rated is still described, by a provider
                // that may see unrated images, or rated again on the way.
                if (job.FollowUp is { } next && job.Status is IndexJobStatus.Done or IndexJobStatus.Failed)
                {
                    queue.Enqueue(job.MachineId, job.Path, next);
                }
            }

            foreach (var result in results)
            {
                foreach (var attempt in result.EmptyAttempts ?? [])
                {
                    if (providers.TryGetValue(attempt.ProviderId, out var gaveNothing))
                        await DescribeProviders.RecordAsync(db, gaveNothing, attempt.InputTokens, attempt.OutputTokens, true, CancellationToken.None);
                }
                if (result.Usage is not { } usage || !providers.TryGetValue(usage.ProviderId, out var provider)) continue;
                var failed = result.Outcome != JobOutcome.Done;
                await DescribeProviders.RecordAsync(db, provider, usage.InputTokens, usage.OutputTokens, failed, CancellationToken.None);
                if (!failed) provider.LastUsedAt = DateTimeOffset.UtcNow;
            }

            // Not cancellable: the GPU time is spent; the results must land.
            await db.SaveChangesAsync(CancellationToken.None);
            if (newFaces.Count > 0) await faceGrouping.GroupAsync(newFaces, CancellationToken.None);
            return TypedResults.NoContent();
        }

        /// <summary>
        /// The providers the worker may use now, with their API keys: enabled, and within budget. A key
        /// this server can't decrypt leaves its provider out.
        /// </summary>
        private static async Task<List<WorkerDescribeProvider>> DescribeProvidersAsync(
            NunamDbContext db, SecretProtector secrets, ILogger<WorkerDescribeProvider> logger, CancellationToken cancellationToken)
        {
            var spend = await DescribeProviders.SpendAsync(db, cancellationToken);
            var providers = await db.DescribeProviders.Where(p => p.Enabled).ToListAsync(cancellationToken);
            var usable = new List<WorkerDescribeProvider>(providers.Count);
            foreach (var p in providers)
            {
                var remaining = DescribeProviders.Remaining(p, spend.GetValueOrDefault(p.Id));
                if (remaining is 0) continue;

                string? apiKey = null;
                if (p.ApiKeyProtected is { } stored && (apiKey = secrets.Unprotect(stored)) is null)
                {
                    logger.LogWarning("The API key of describe provider {Name} can't be decrypted with this server's secrets key", p.Name);
                    continue;
                }
                usable.Add(new WorkerDescribeProvider(p.Id, p.Name, p.Kind, p.BaseUrl, apiKey, p.Model, p.Prompt,
                    p.MaxOutputTokens, p.DisableReasoning, p.Priority, p.Concurrency, p.TakesOverflow,
                    p.InputPricePerMillion, p.OutputPricePerMillion, remaining,
                    p.IncludePatterns, p.ExcludePatterns, p.MaxSafety, p.RequireVisionCheck));
            }
            return usable;
        }

        private static async Task<WorkerSafetyCheck> SafetyCheckAsync(NunamDbContext db, CancellationToken cancellationToken)
        {
            var settings = await db.SafetyCheckSettings.FirstOrDefaultAsync(cancellationToken) ?? new SafetyCheckSettings();
            return new WorkerSafetyCheck(settings.Mode, settings.VisionKind, settings.VisionBaseUrl, settings.VisionModel);
        }

        private static async Task<Results<NoContent, NotFound>> ProviderStatusAsync(
            Guid id, DescribeProviderStatus status, NunamDbContext db, CancellationToken cancellationToken)
        {
            var error = status.Error is { Length: > 1000 } e ? e[..1000] : status.Error;
            var updated = await db.DescribeProviders.Where(p => p.Id == id)
                .ExecuteUpdateAsync(p => p
                    .SetProperty(x => x.LastError, error)
                    .SetProperty(x => x.LastErrorAt, x => error == null ? x.LastErrorAt : DateTimeOffset.UtcNow), cancellationToken);
            return updated == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
        }

        private static async Task<Results<Ok<StaleRecovery>, ValidationProblem>> RecoverAsync(
            WorkerRecoverRequest request, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (!IsWorkerKind(request.Kind)) return KindProblem();
            return TypedResults.Ok(await new JobQueue(db).RecoverStaleAsync(
                request.Kind, TimeSpan.FromMinutes(Math.Max(1, request.StaleMinutes)), Math.Max(1, request.MaxAttempts),
                cancellationToken: cancellationToken));
        }

        private static NoContent FaceStatus(WorkerFaceStatus status, FaceWorkerStatus faces)
        {
            faces.Set(status.Error is { Length: > 1000 } e ? e[..1000] : status.Error);
            return TypedResults.NoContent();
        }

        private static void Fail(IndexJob job, string error)
        {
            job.Status = IndexJobStatus.Failed;
            job.Error = error.Length <= 2000 ? error : error[..2000];
        }

        private static ValidationProblem KindProblem() =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Use describe, embed, classify or faces."] });
    }
}
