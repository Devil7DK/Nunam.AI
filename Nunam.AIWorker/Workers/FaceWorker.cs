using Microsoft.Extensions.Options;
using Nunam.Core.Agents;
using Nunam.Core.AI.Faces;
using Nunam.Core.Entities;
using Nunam.Core.Jobs;

namespace Nunam.AIWorker.Workers
{
    /// <summary>
    /// Consumes <see cref="IndexJobKind.Faces"/> jobs: finds the faces in each preview and sends them back,
    /// and the server groups them into people. Runs only once the face models are in
    /// <see cref="AIWorkerOptions.FaceModelFolder"/>, and tells the server whether they are.
    /// </summary>
    public class FaceWorker(WorkerServer server, IOptions<AIWorkerOptions> options, ILogger<FaceWorker> logger) : PollingWorker(logger)
    {
        /// <summary>How often missing models are looked for again, and the server told again, since it keeps the answer only in memory.</summary>
        private static readonly TimeSpan Recheck = TimeSpan.FromMinutes(5);

        private readonly AIWorkerOptions _options = options.Value;
        private readonly ILogger<FaceWorker> _logger = logger;
        private readonly ResultOutbox _outbox = new(server, logger);
        private FaceAnalyzer? _analyzer;
        private string? _loadError;
        private DateTimeOffset _nextLoad = DateTimeOffset.MinValue;
        private DateTimeOffset _nextReport = DateTimeOffset.MinValue;

        protected override string Name => nameof(FaceWorker);
        protected override TimeSpan IdleInterval => TimeSpan.FromSeconds(_options.IdlePollSeconds);
        protected override TimeSpan MinBackoff => TimeSpan.FromSeconds(_options.MinBackoffSeconds);
        protected override TimeSpan MaxBackoff => TimeSpan.FromSeconds(_options.MaxBackoffSeconds);

        protected override async Task RecoverStaleAsync(CancellationToken cancellationToken)
        {
            var (requeued, failed) = await server.RecoverAsync(IndexJobKind.Faces, _options.StaleJobMinutes, _options.MaxAttempts, cancellationToken);
            if (requeued > 0) _logger.LogWarning("Requeued {Count} stale Faces job(s)", requeued);
            if (failed > 0) _logger.LogError("Gave up on {Count} Faces job(s) that stopped the worker {Max} times", failed, _options.MaxAttempts);
        }

        protected override async Task<PollResult> PollAsync(CancellationToken cancellationToken)
        {
            if (!await _outbox.SendAsync(cancellationToken)) return PollResult.Backoff;
            if (!await EnsureLoadedAsync(cancellationToken) || _analyzer is not { } analyzer) return PollResult.NoWork;

            var jobs = await server.ClaimAsync(IndexJobKind.Faces, Math.Max(1, _options.FaceConcurrency), 0, cancellationToken);
            if (jobs.Count == 0) return PollResult.NoWork;

            var results = await Task.WhenAll(jobs.Select(job => Task.Run(() => Analyze(analyzer, job), CancellationToken.None)));
            foreach (var result in results) _outbox.Add(result);
            return await _outbox.SendAsync(CancellationToken.None) ? PollResult.DidWork : PollResult.Backoff;
        }

        /// <summary>Loads the models, retrying while they're missing, and tells the server; false while it can't be told.</summary>
        private async Task<bool> EnsureLoadedAsync(CancellationToken cancellationToken)
        {
            if (_analyzer is null && DateTimeOffset.UtcNow >= _nextLoad)
            {
                _nextLoad = DateTimeOffset.UtcNow + Recheck;
                var folder = Path.Combine(AppContext.BaseDirectory, _options.FaceModelFolder);
                try
                {
                    _analyzer = await FaceAnalyzer.LoadAsync(folder, cancellationToken);
                    _loadError = null;
                    _logger.LogInformation("Face models loaded from {Folder}", folder);
                }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
                {
                    var changed = _loadError != ex.Message;
                    _loadError = ex.Message;
                    if (changed) _logger.LogWarning("Faces are off: {Error}", ex.Message);
                }
                _nextReport = DateTimeOffset.MinValue;
            }
            if (DateTimeOffset.UtcNow >= _nextReport)
            {
                try
                {
                    await server.ReportFaceStatusAsync(_loadError, cancellationToken);
                    _nextReport = DateTimeOffset.UtcNow + Recheck;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Could not tell the server whether faces are on");
                    return false;
                }
            }
            return true;
        }

        private WorkerJobResult Analyze(FaceAnalyzer analyzer, WorkerJob job)
        {
            if (job.PreviewImage is not { Length: > 0 } preview) return Result(job, JobOutcome.Failed, "File has no preview image to search for faces.");
            try
            {
                var faces = analyzer.Analyze(preview, _options.FaceMinScore, _options.FaceMinPixels);
                return Result(job, JobOutcome.Done, faces: faces);
            }
            catch (InvalidDataException ex)
            {
                _logger.LogWarning(ex, "Could not search {Path} for faces", job.Path);
                return Result(job, JobOutcome.Failed, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Finding faces failed; handing {Path} back", job.Path);
                return Result(job, JobOutcome.Returned);
            }
        }

        private static WorkerJobResult Result(WorkerJob job, JobOutcome outcome, string? error = null, IReadOnlyList<FaceFinding>? faces = null) =>
            new(job.Id, outcome, error is { Length: > 2000 } ? error[..2000] : error, null, null, false, Faces: faces);
    }
}
