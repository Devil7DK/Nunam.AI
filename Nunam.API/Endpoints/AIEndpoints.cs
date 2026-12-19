using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.API.Services;
using Nunam.Core.AI;
using Nunam.Core.AI.Safety;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using Nunam.Core.Files;

namespace Nunam.API.Endpoints
{
    /// <summary>The AI settings page: describe providers, their spend, and the embedding model in use.</summary>
    public static class AIEndpoints
    {
        public static IEndpointRouteBuilder MapAIEndpoints(this IEndpointRouteBuilder app)
        {
            var ai = app.MapGroup("/api/ai").RequireAuthorization(Policies.Admin);
            ai.MapGet("/", GetAsync);
            ai.MapPost("/providers", CreateAsync);
            ai.MapPut("/providers/{id:guid}", UpdateAsync);
            ai.MapDelete("/providers/{id:guid}", DeleteAsync);
            ai.MapPost("/providers/{id:guid}/test", TestAsync);
            ai.MapPut("/safety-check", UpdateSafetyCheckAsync);
            ai.MapPost("/safety-check/test", TestSafetyCheckAsync);
            ai.MapPost("/safety-check/backfill", BackfillAsync);
            ai.MapGet("/faces", GetFacesAsync);
            ai.MapPut("/faces", UpdateFacesAsync);
            ai.MapPost("/faces/backfill", BackfillFacesAsync);
            ai.MapDelete("/faces", DeleteFacesAsync);
            ai.MapGet("/image-search", GetImageSearchAsync);
            ai.MapPost("/image-search/backfill", BackfillImageSearchAsync);
            return app;
        }

        private static async Task<AISettings> GetAsync(
            NunamDbContext db, IOptions<AIOptions> ai, SecretProtector secrets, CancellationToken cancellationToken)
        {
            var spend = await DescribeProviders.SpendAsync(db, cancellationToken);
            var providers = await db.DescribeProviders.OrderBy(p => p.Priority).ThenBy(p => p.Name).ToListAsync(cancellationToken);

            var counts = await db.IndexJobs
                .Where(j => j.Kind == IndexJobKind.Describe || j.Kind == IndexJobKind.Classify)
                .GroupBy(j => new { j.Kind, j.Status })
                .Select(g => new { g.Key.Kind, g.Key.Status, Count = g.Count() })
                .ToListAsync(cancellationToken);
            var jobs = counts.Where(c => c.Kind == IndexJobKind.Describe).ToDictionary(c => c.Status, c => c.Count);
            var classify = counts.Where(c => c.Kind == IndexJobKind.Classify).ToDictionary(c => c.Status, c => c.Count);

            var describedBy = await db.Files
                .Where(f => f.Description != null)
                .GroupBy(f => new { f.DescriptionModel, f.DescriptionProvider })
                .Select(g => new DescribedByCount(g.Key.DescriptionModel, g.Key.DescriptionProvider, g.Count()))
                .ToListAsync(cancellationToken);

            var safety = await db.Files
                .Where(f => f.PreviewImage != null)
                .GroupBy(f => new { f.Safety, f.SafetySource })
                .Select(g => new SafetyCount(g.Key.Safety, g.Key.SafetySource, g.Count()))
                .ToListAsync(cancellationToken);
            var check = await db.SafetyCheckSettings.FirstOrDefaultAsync(cancellationToken) ?? new SafetyCheckSettings();

            var options = ai.Value;
            return new AISettings(
                new EmbeddingSettings(options.Provider, options.BaseUrl, options.EmbeddingModel, options.EmbeddingDimensions),
                secrets.IsConfigured, DescribePrompts.Default, DescribePrompts.Short,
                [.. providers.Select(p => Summarize(p, spend.GetValueOrDefault(p.Id)))],
                new DescribeQueue(jobs.GetValueOrDefault(IndexJobStatus.Pending), jobs.GetValueOrDefault(IndexJobStatus.Processing),
                    jobs.GetValueOrDefault(IndexJobStatus.Done), jobs.GetValueOrDefault(IndexJobStatus.Failed)),
                [.. describedBy.OrderByDescending(d => d.Files)],
                new SafetyCheckInfo(check.Mode, check.VisionKind, check.VisionBaseUrl, check.VisionModel,
                    VisionSafetyClassifier.Prompt, LocalSafetyClassifier.ModelName),
                [.. safety.OrderBy(c => c.Safety is null).ThenBy(c => c.Safety).ThenBy(c => c.Source)],
                new DescribeQueue(classify.GetValueOrDefault(IndexJobStatus.Pending), classify.GetValueOrDefault(IndexJobStatus.Processing),
                    classify.GetValueOrDefault(IndexJobStatus.Done), classify.GetValueOrDefault(IndexJobStatus.Failed)));
        }

        /// <summary>
        /// Queues a Classify job for every image with a preview and no rating that isn't already
        /// queued for rating or describing. They wait behind new files, and go one at a time while
        /// anything waits to be described.
        /// </summary>
        private static async Task<Results<Ok<SafetyBackfillResult>, ValidationProblem>> BackfillAsync(
            NunamDbContext db, CancellationToken cancellationToken)
        {
            var settings = await db.SafetyCheckSettings.FirstOrDefaultAsync(cancellationToken);
            if (settings is null or { Mode: SafetyCheckMode.Off })
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["mode"] = ["Turn the safety check on first."] });
            }

            // One statement over every file; a large index needs longer than the default 30 s.
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            var queued = await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO index_jobs (id, machine_id, path, kind, status, stage, attempts, created, last_modified)
                SELECT gen_random_uuid(), f.machine_id, f.path, 'Classify', 'Pending', 'None', 0, now(), now()
                FROM files f
                WHERE f.preview_image IS NOT NULL AND f.safety IS NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM index_jobs j
                      WHERE j.machine_id = f.machine_id AND j.path = f.path
                        AND j.kind IN ('Classify', 'Describe') AND j.status IN ('Pending', 'Processing'))
                """, cancellationToken);
            return TypedResults.Ok(new SafetyBackfillResult(queued));
        }

        private static async Task<ImageSearchInfo> GetImageSearchAsync(NunamDbContext db, ImageSearch images, CancellationToken cancellationToken)
        {
            await images.EnsureLoadedAsync(cancellationToken);
            var visual = db.Files.Where(f => f.PreviewImage != null && (f.FileType == FileType.Image || f.FileType == FileType.Video));
            var jobs = await db.IndexJobs.Where(j => j.Kind == IndexJobKind.ImageEmbed)
                .GroupBy(j => j.Status).Select(g => new { Status = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Status, g => g.Count, cancellationToken);
            return new ImageSearchInfo(
                images.Error,
                await visual.CountAsync(cancellationToken),
                await visual.CountAsync(f => f.ImageEmbedding != null, cancellationToken),
                new DescribeQueue(jobs.GetValueOrDefault(IndexJobStatus.Pending), jobs.GetValueOrDefault(IndexJobStatus.Processing),
                    jobs.GetValueOrDefault(IndexJobStatus.Done), jobs.GetValueOrDefault(IndexJobStatus.Failed)));
        }

        private static async Task<ImageSearchBackfillResult> BackfillImageSearchAsync(NunamDbContext db, CancellationToken cancellationToken)
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            var queued = await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO index_jobs (id, machine_id, path, kind, status, stage, attempts, created, last_modified)
                SELECT gen_random_uuid(), f.machine_id, f.path, 'ImageEmbed', 'Pending', 'None', 0, now(), now()
                FROM files f
                WHERE f.preview_image IS NOT NULL AND f.image_embedding IS NULL AND f.file_type IN ('Image', 'Video')
                  AND NOT EXISTS (
                      SELECT 1 FROM index_jobs j
                      WHERE j.machine_id = f.machine_id AND j.path = f.path
                        AND j.kind = 'ImageEmbed' AND j.status IN ('Pending', 'Processing'))
                """, cancellationToken);
            return new ImageSearchBackfillResult(queued);
        }

        private static async Task<FaceSettingsInfo> GetFacesAsync(NunamDbContext db, FaceWorkerStatus worker, CancellationToken cancellationToken)
        {
            var enabled = await db.FaceSettings.AnyAsync(s => s.Enabled, cancellationToken);
            var images = db.Files.Where(f => f.PreviewImage != null && (f.FileType == FileType.Image || f.FileType == FileType.Video));
            var jobs = await db.IndexJobs.Where(j => j.Kind == IndexJobKind.Faces)
                .GroupBy(j => j.Status).Select(g => new { Status = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Status, g => g.Count, cancellationToken);
            var report = worker.Last;
            return new FaceSettingsInfo(
                enabled, report?.Error, report?.At,
                await images.CountAsync(cancellationToken),
                await images.CountAsync(f => f.FacesScannedAt != null, cancellationToken),
                await db.Faces.CountAsync(cancellationToken),
                await db.People.CountAsync(cancellationToken),
                await db.People.CountAsync(p => p.Name != null, cancellationToken),
                new DescribeQueue(jobs.GetValueOrDefault(IndexJobStatus.Pending), jobs.GetValueOrDefault(IndexJobStatus.Processing),
                    jobs.GetValueOrDefault(IndexJobStatus.Done), jobs.GetValueOrDefault(IndexJobStatus.Failed)));
        }

        private static async Task<FaceSettingsInfo> UpdateFacesAsync(
            FaceSettingsRequest request, NunamDbContext db, FaceWorkerStatus worker, CancellationToken cancellationToken)
        {
            var settings = await db.FaceSettings.AsTracking().FirstOrDefaultAsync(cancellationToken);
            if (settings is null)
            {
                settings = new FaceSettings();
                db.FaceSettings.Add(settings);
            }
            settings.Enabled = request.Enabled;
            await db.SaveChangesAsync(cancellationToken);
            // Faces already found stay; turning faces off only stops looking for more.
            if (!request.Enabled)
            {
                await db.IndexJobs.Where(j => j.Kind == IndexJobKind.Faces && j.Status == IndexJobStatus.Pending).ExecuteDeleteAsync(cancellationToken);
            }
            return await GetFacesAsync(db, worker, cancellationToken);
        }

        private static async Task<Results<Ok<FaceBackfillResult>, ValidationProblem>> BackfillFacesAsync(
            NunamDbContext db, CancellationToken cancellationToken)
        {
            if (!await db.FaceSettings.AnyAsync(s => s.Enabled, cancellationToken))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["enabled"] = ["Turn faces on first."] });
            }
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            var queued = await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO index_jobs (id, machine_id, path, kind, status, stage, attempts, created, last_modified)
                SELECT gen_random_uuid(), f.machine_id, f.path, 'Faces', 'Pending', 'None', 0, now(), now()
                FROM files f
                WHERE f.preview_image IS NOT NULL AND f.faces_scanned_at IS NULL AND f.file_type IN ('Image', 'Video')
                  AND NOT EXISTS (
                      SELECT 1 FROM index_jobs j
                      WHERE j.machine_id = f.machine_id AND j.path = f.path
                        AND j.kind = 'Faces' AND j.status IN ('Pending', 'Processing'))
                """, cancellationToken);
            return TypedResults.Ok(new FaceBackfillResult(queued));
        }

        /// <summary>Forgets every face and person, so faces can be turned off for good or found again from scratch.</summary>
        private static async Task<FaceSettingsInfo> DeleteFacesAsync(NunamDbContext db, FaceWorkerStatus worker, CancellationToken cancellationToken)
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
            {
                await db.IndexJobs.Where(j => j.Kind == IndexJobKind.Faces && j.Status == IndexJobStatus.Pending).ExecuteDeleteAsync(cancellationToken);
                await db.Faces.ExecuteDeleteAsync(cancellationToken);
                await db.People.ExecuteDeleteAsync(cancellationToken);
                await db.Files.Where(f => f.FacesScannedAt != null)
                    .ExecuteUpdateAsync(f => f.SetProperty(x => x.FacesScannedAt, (DateTimeOffset?)null), cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            return await GetFacesAsync(db, worker, cancellationToken);
        }

        private static async Task<Results<Ok<SafetyCheckInfo>, ValidationProblem>> UpdateSafetyCheckAsync(
            SafetyCheckRequest request, NunamDbContext db, CancellationToken cancellationToken)
        {
            var errors = new Dictionary<string, string[]>();
            if (!EnumNames.TryParse<SafetyCheckMode>(request.Mode, out var mode)) errors["mode"] = ["Use off, local or vision."];
            if (!EnumNames.TryParse<AIProvider>(request.VisionKind, out var kind)) errors["visionKind"] = ["Use ollama or openAICompatible."];
            var url = request.VisionBaseUrl?.Trim();
            var model = request.VisionModel?.Trim();
            if (!string.IsNullOrEmpty(url) && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")))
            {
                errors["visionBaseUrl"] = ["Use an http or https address."];
            }
            if (model is { Length: > 200 }) errors["visionModel"] = ["Use at most 200 characters."];
            if (mode == SafetyCheckMode.Vision && (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(model)))
            {
                errors["mode"] = ["The vision check needs the model's address and name."];
            }
            if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

            var settings = await db.SafetyCheckSettings.AsTracking().FirstOrDefaultAsync(cancellationToken);
            if (settings is null)
            {
                settings = new SafetyCheckSettings();
                db.SafetyCheckSettings.Add(settings);
            }
            settings.Mode = mode;
            settings.VisionKind = kind;
            settings.VisionBaseUrl = string.IsNullOrEmpty(url) ? null : url;
            settings.VisionModel = string.IsNullOrEmpty(model) ? null : model;
            await db.SaveChangesAsync(cancellationToken);
            return TypedResults.Ok(new SafetyCheckInfo(settings.Mode, settings.VisionKind, settings.VisionBaseUrl, settings.VisionModel,
                VisionSafetyClassifier.Prompt, LocalSafetyClassifier.ModelName));
        }

        /// <summary>Rates a random indexed image with the saved vision model, without storing the rating.</summary>
        private static async Task<Results<Ok<SafetyTestResult>, ValidationProblem>> TestSafetyCheckAsync(
            NunamDbContext db, CancellationToken cancellationToken)
        {
            var settings = await db.SafetyCheckSettings.FirstOrDefaultAsync(cancellationToken);
            if (settings is not { VisionBaseUrl: { } url, VisionModel: { } model })
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["visionModel"] = ["Save the vision model's address and name first."] });
            }
            var sample = await db.Files
                .Where(f => f.PreviewImage != null)
                .OrderBy(_ => EF.Functions.Random())
                .Select(f => new { f.FileName, f.Path, f.Extension, f.PreviewImage })
                .FirstOrDefaultAsync(cancellationToken);
            if (sample is null)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["visionModel"] = ["No indexed file has a preview to rate yet."] });
            }

            var watch = Stopwatch.StartNew();
            using var vision = new VisionSafetyClassifier(settings.VisionKind, url, model, TimeSpan.FromSeconds(90));
            try
            {
                var verdict = await vision.ClassifyAsync(sample.PreviewImage!,
                    MediaTypes.Detect(sample.PreviewImage!, sample.Extension ?? Path.GetExtension(sample.FileName)), cancellationToken);
                return TypedResults.Ok(new SafetyTestResult(sample.FileName, sample.Path, verdict.Safety, null, watch.Elapsed.TotalSeconds));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return TypedResults.Ok(new SafetyTestResult(sample.FileName, sample.Path, null, ex.Message, watch.Elapsed.TotalSeconds));
            }
        }

        private static DescribeProviderSummary Summarize(DescribeProvider p, ProviderSpend? spend)
        {
            var status = !p.Enabled ? "disabled"
                : DescribeProviders.Remaining(p, spend) is 0 ? "budget"
                : p.LastErrorAt is { } failed && (p.LastUsedAt is null || failed > p.LastUsedAt) ? "error"
                : "ok";
            return new DescribeProviderSummary(
                p.Id, p.Name, p.Kind, p.BaseUrl, p.ApiKeyProtected is not null, p.Model, p.Prompt,
                p.MaxOutputTokens, p.DisableReasoning, p.Priority, p.Concurrency, p.TakesOverflow, p.Enabled,
                p.InputPricePerMillion, p.OutputPricePerMillion, p.BudgetUsd, p.BudgetPeriod,
                spend?.ThisPeriod ?? 0, spend?.Total ?? 0, spend?.RequestsToday ?? 0, spend?.FailuresToday ?? 0,
                p.LastUsedAt, p.LastError, p.LastErrorAt, status,
                p.IncludePatterns, p.ExcludePatterns, p.MaxSafety, p.RequireVisionCheck);
        }

        private static async Task<Results<Created<DescribeProviderSummary>, ValidationProblem>> CreateAsync(
            DescribeProviderRequest request, NunamDbContext db, SecretProtector secrets, CancellationToken cancellationToken)
        {
            var provider = new DescribeProvider();
            var errors = await ApplyAsync(provider, request, db, secrets, cancellationToken);
            if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

            db.DescribeProviders.Add(provider);
            await db.SaveChangesAsync(cancellationToken);
            return TypedResults.Created($"/api/ai/providers/{provider.Id}", Summarize(provider, null));
        }

        private static async Task<Results<Ok<DescribeProviderSummary>, NotFound, ValidationProblem>> UpdateAsync(
            Guid id, DescribeProviderRequest request, NunamDbContext db, SecretProtector secrets, CancellationToken cancellationToken)
        {
            var provider = await db.DescribeProviders.AsTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
            if (provider is null) return TypedResults.NotFound();

            var errors = await ApplyAsync(provider, request, db, secrets, cancellationToken);
            if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

            await db.SaveChangesAsync(cancellationToken);
            var spend = await DescribeProviders.SpendAsync(db, cancellationToken);
            return TypedResults.Ok(Summarize(provider, spend.GetValueOrDefault(provider.Id)));
        }

        private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, NunamDbContext db, CancellationToken cancellationToken)
        {
            var deleted = await db.DescribeProviders.Where(p => p.Id == id).ExecuteDeleteAsync(cancellationToken);
            return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
        }

        /// <summary>
        /// Describes one random indexed image with the provider as saved, through the API rather than the
        /// AI worker, and counts it toward the provider's spend.
        /// </summary>
        private static async Task<Results<Ok<DescribeTestResult>, NotFound, ValidationProblem>> TestAsync(
            Guid id, NunamDbContext db, SecretProtector secrets, CancellationToken cancellationToken)
        {
            var provider = await db.DescribeProviders.AsTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
            if (provider is null) return TypedResults.NotFound();

            // Only an image the provider may see: a test must not send what the queue would keep from it.
            var candidates = db.Files.Where(f => f.PreviewImage != null);
            if (provider.MaxSafety is { } max)
            {
                // Listed rather than compared: the ratings are stored as names.
                ImageSafety?[] allowed = [.. Enum.GetValues<ImageSafety>().Where(s => s <= max).Select(s => (ImageSafety?)s)];
                candidates = candidates.Where(f => allowed.Contains(f.Safety)
                    && (!provider.RequireVisionCheck || f.SafetySource == SafetySource.Vision));
            }
            var rules = new ProviderPathRules(provider.IncludePatterns, provider.ExcludePatterns);
            var picks = await candidates
                .OrderBy(_ => EF.Functions.Random())
                .Take(200)
                .Select(f => new { f.FileName, f.Path, f.Extension })
                .ToListAsync(cancellationToken);
            var pick = picks.FirstOrDefault(f => rules.Allows(f.Path));
            if (pick is null)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["provider"] = [provider.MaxSafety is null && rules.IsEmpty
                        ? "No indexed file has a preview to describe yet."
                        : "No indexed image this provider may see was found: it needs one that matches its patterns and is rated within its limit."],
                });
            }
            var sample = await db.Files
                .Where(f => f.Path == pick.Path && f.FileName == pick.FileName)
                .Select(f => new { f.FileName, f.Path, f.Extension, f.PreviewImage })
                .FirstAsync(cancellationToken);

            string? apiKey = null;
            if (provider.ApiKeyProtected is { } stored && (apiKey = secrets.Unprotect(stored)) is null)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["apiKey"] = ["The stored API key can't be decrypted with this server's secrets key. Enter it again."],
                });
            }

            var watch = Stopwatch.StartNew();
            using var describer = new ImageDescriber(provider.Kind, provider.BaseUrl, apiKey, provider.Model, provider.Prompt,
                provider.MaxOutputTokens, provider.DisableReasoning, TimeSpan.FromSeconds(90));
            try
            {
                var outcome = await describer.DescribeAsync(sample.PreviewImage!,
                    MediaTypes.Detect(sample.PreviewImage!, sample.Extension ?? Path.GetExtension(sample.FileName)), cancellationToken);
                await DescribeProviders.RecordAsync(db, provider, outcome.InputTokens, outcome.OutputTokens, failed: false, cancellationToken);
                provider.LastUsedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                return TypedResults.Ok(new DescribeTestResult(sample.FileName, sample.Path, outcome.Text, null,
                    outcome.InputTokens, outcome.OutputTokens, DescribeProviders.Cost(provider, outcome.InputTokens, outcome.OutputTokens),
                    watch.Elapsed.TotalSeconds));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                provider.LastError = Truncate(ex.Message, 1000);
                provider.LastErrorAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
                return TypedResults.Ok(new DescribeTestResult(sample.FileName, sample.Path, null, ex.Message, 0, 0, 0, watch.Elapsed.TotalSeconds));
            }
        }

        private static async Task<Dictionary<string, string[]>> ApplyAsync(
            DescribeProvider provider, DescribeProviderRequest request, NunamDbContext db, SecretProtector secrets,
            CancellationToken cancellationToken)
        {
            var errors = new Dictionary<string, string[]>();
            var name = request.Name?.Trim() ?? "";
            if (name.Length is 0 or > 100) errors["name"] = ["Use 1 to 100 characters."];
            else if (await db.DescribeProviders.AnyAsync(p => p.Name == name && p.Id != provider.Id, cancellationToken))
            {
                errors["name"] = ["Another provider has that name."];
            }

            if (!EnumNames.TryParse<AIProvider>(request.Kind, out var kind)) errors["kind"] = ["Use ollama or openAICompatible."];

            var baseUrl = request.BaseUrl?.Trim() ?? "";
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                errors["baseUrl"] = ["Use an http or https address."];
            }

            var model = request.Model?.Trim() ?? "";
            if (model.Length is 0 or > 200) errors["model"] = ["Use 1 to 200 characters."];
            if (request.Prompt is { Length: > 4000 }) errors["prompt"] = ["Use at most 4000 characters."];
            if (request.MaxOutputTokens is < 16 or > 16384) errors["maxOutputTokens"] = ["Use 16 to 16384."];
            if (request.Priority is < 1 or > 100) errors["priority"] = ["Use 1 to 100."];
            if (request.Concurrency is < 1 or > 32) errors["concurrency"] = ["Use 1 to 32."];
            if (request.InputPricePerMillion is < 0 or > 1000) errors["inputPricePerMillion"] = ["Use 0 to 1000."];
            if (request.OutputPricePerMillion is < 0 or > 1000) errors["outputPricePerMillion"] = ["Use 0 to 1000."];
            if (request.BudgetUsd is <= 0 or > 1_000_000) errors["budgetUsd"] = ["Use more than 0, or leave it empty for no budget."];
            if (!EnumNames.TryParse<BudgetPeriod>(request.BudgetPeriod, out var period)) errors["budgetPeriod"] = ["Use total or monthly."];

            if (request.ApiKey is { Length: > 0 } && !secrets.IsConfigured)
            {
                errors["apiKey"] = [$"The server has no secrets key to store API keys with. Set NUNAM_SECRETS_KEY in its .env (openssl rand -base64 32) and restart it."];
            }
            else if (request.ApiKey is { Length: > 1000 })
            {
                errors["apiKey"] = ["Use at most 1000 characters."];
            }

            string[] Clean(string[]? patterns) => [.. (patterns ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct()];
            var include = Clean(request.IncludePatterns);
            var exclude = Clean(request.ExcludePatterns);
            if (include.Length > 100 || include.Any(p => p.Length > 260 || p.Any(char.IsControl))) errors["includePatterns"] = ["Use at most 100 patterns of up to 260 characters."];
            if (exclude.Length > 100 || exclude.Any(p => p.Length > 260 || p.Any(char.IsControl))) errors["excludePatterns"] = ["Use at most 100 patterns of up to 260 characters."];
            ImageSafety? maxSafety = null;
            if (!string.IsNullOrWhiteSpace(request.MaxSafety))
            {
                if (EnumNames.TryParse<ImageSafety>(request.MaxSafety, out var parsedSafety)) maxSafety = parsedSafety;
                else errors["maxSafety"] = ["Use safe, sensitive, explicit, or nothing for any image."];
            }

            if (errors.Count > 0) return errors;

            provider.IncludePatterns = include;
            provider.ExcludePatterns = exclude;
            provider.MaxSafety = maxSafety;
            provider.RequireVisionCheck = maxSafety is not null && request.RequireVisionCheck;
            provider.Name = name;
            provider.Kind = kind;
            provider.BaseUrl = baseUrl;
            provider.Model = model;
            provider.Prompt = string.IsNullOrWhiteSpace(request.Prompt) ? null : request.Prompt.Trim();
            provider.MaxOutputTokens = request.MaxOutputTokens;
            provider.DisableReasoning = request.DisableReasoning;
            provider.Priority = request.Priority;
            provider.Concurrency = request.Concurrency;
            provider.TakesOverflow = request.TakesOverflow;
            provider.Enabled = request.Enabled;
            provider.InputPricePerMillion = request.InputPricePerMillion;
            provider.OutputPricePerMillion = request.OutputPricePerMillion;
            provider.BudgetUsd = request.BudgetUsd;
            provider.BudgetPeriod = period;
            if (request.ApiKey is not null)
            {
                provider.ApiKeyProtected = request.ApiKey.Length == 0 ? null : secrets.Protect(request.ApiKey.Trim());
            }
            // A changed setup deserves a fresh start: the old error may not apply.
            provider.LastError = null;
            provider.LastErrorAt = null;
            return errors;
        }

        private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
    }
}
