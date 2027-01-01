using Microsoft.Extensions.Options;
using Nunam.AIWorker.Metrics;
using Nunam.Core.Agents;
using Nunam.Core.AI.Safety;
using Nunam.Core.Entities;
using Nunam.Core.Files;
using Nunam.Core.Jobs;

namespace Nunam.AIWorker.Workers
{
    /// <summary>
    /// Consumes <see cref="IndexJobKind.Classify"/> jobs: rates each preview with the safety check and
    /// sends the rating back; the server then queues the job's follow-up, if any. In vision mode a
    /// failure of the vision model hands the job back rather than settling for the local classifier,
    /// whose rating a provider may not accept.
    /// </summary>
    public class ClassifyWorker(
        WorkerServer server,
        SafetyChecks safetyChecks,
        IOptions<AIWorkerOptions> options,
        ILogger<ClassifyWorker> logger) : PollingWorker(logger)
    {
        private readonly AIWorkerOptions _options = options.Value;
        private readonly ILogger<ClassifyWorker> _logger = logger;
        private readonly ResultOutbox _outbox = new(server, logger);

        protected override string Name => nameof(ClassifyWorker);
        protected override TimeSpan IdleInterval => TimeSpan.FromSeconds(_options.IdlePollSeconds);
        protected override TimeSpan MinBackoff => TimeSpan.FromSeconds(_options.MinBackoffSeconds);
        protected override TimeSpan MaxBackoff => TimeSpan.FromSeconds(_options.MaxBackoffSeconds);

        protected override async Task RecoverStaleAsync(CancellationToken cancellationToken)
        {
            var (requeued, failed) = await server.RecoverAsync(IndexJobKind.Classify, _options.StaleJobMinutes, _options.MaxAttempts, cancellationToken);
            if (requeued > 0) _logger.LogWarning("Requeued {Count} stale Classify job(s)", requeued);
            if (failed > 0) _logger.LogError("Gave up on {Count} Classify job(s) that stopped the worker {Max} times", failed, _options.MaxAttempts);
        }

        protected override async Task<PollResult> PollAsync(CancellationToken cancellationToken)
        {
            if (!await _outbox.SendAsync(cancellationToken)) return PollResult.Backoff;
            if (safetyChecks.Current is not { Mode: not SafetyCheckMode.Off } checker) return PollResult.NoWork;

            var jobs = await server.ClaimAsync(IndexJobKind.Classify, Math.Max(1, _options.ClassifyConcurrency), 0, cancellationToken);
            if (jobs.Count == 0) return PollResult.NoWork;

            var results = await Task.WhenAll(jobs.Select(job => ClassifyAsync(checker, job, cancellationToken)));
            foreach (var result in results) _outbox.Add(result);
            var outage = results.Any(r => r.Outcome == JobOutcome.Returned) && !cancellationToken.IsCancellationRequested;

            // Not cancellable: the ratings cost GPU time and must land even when shutdown starts.
            return await _outbox.SendAsync(CancellationToken.None) && !outage ? PollResult.DidWork : PollResult.Backoff;
        }

        private async Task<WorkerJobResult> ClassifyAsync(SafetyChecker checker, WorkerJob job, CancellationToken cancellationToken)
        {
            if (job.PreviewImage is not { Length: > 0 } preview)
            {
                return Result(job, JobOutcome.Failed, "File has no preview image to rate.");
            }
            try
            {
                var mediaType = MediaTypes.Detect(preview, job.Extension ?? Path.GetExtension(job.FileName));
                var verdict = await WorkerMetrics.TimeAsync("safety", "safety-check", checker.Model,
                    () => checker.CheckAsync(preview, mediaType, cancellationToken, fallBack: false), cancellationToken);
                return verdict is null ? Result(job, JobOutcome.Returned) : Result(job, JobOutcome.Done, safety: verdict);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Result(job, JobOutcome.Returned);
            }
            catch (InvalidDataException ex)
            {
                // The preview itself can't be read or rated: retrying won't help.
                _logger.LogWarning(ex, "Could not rate {Path}", job.Path);
                return Result(job, JobOutcome.Failed, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The safety check failed; handing {Path} back", job.Path);
                return Result(job, JobOutcome.Returned);
            }
        }

        private static WorkerJobResult Result(WorkerJob job, JobOutcome outcome, string? error = null, SafetyVerdict? safety = null) =>
            new(job.Id, outcome, error is { Length: > 2000 } ? error[..2000] : error, null, null, false, Safety: safety);
    }
}
