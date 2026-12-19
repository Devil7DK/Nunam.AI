using Microsoft.Extensions.Options;
using Nunam.Core.Agents;
using Nunam.Core.AI.Images;
using Nunam.Core.Entities;
using Nunam.Core.Jobs;

namespace Nunam.AIWorker.Workers
{
    /// <summary>
    /// Consumes <see cref="IndexJobKind.ImageEmbed"/> jobs: reads each preview with SigLIP's vision model and
    /// sends the vector back, for searching with a picture or with words.
    /// </summary>
    public class ImageEmbedWorker(WorkerServer server, IOptions<AIWorkerOptions> options, ILogger<ImageEmbedWorker> logger) : PollingWorker(logger)
    {
        private static readonly TimeSpan Recheck = TimeSpan.FromMinutes(5);

        private readonly AIWorkerOptions _options = options.Value;
        private readonly ILogger<ImageEmbedWorker> _logger = logger;
        private readonly ResultOutbox _outbox = new(server, logger);
        private PictureEncoder? _encoder;
        private string? _loadError;
        private DateTimeOffset _nextLoad = DateTimeOffset.MinValue;

        protected override string Name => nameof(ImageEmbedWorker);
        protected override TimeSpan IdleInterval => TimeSpan.FromSeconds(_options.IdlePollSeconds);
        protected override TimeSpan MinBackoff => TimeSpan.FromSeconds(_options.MinBackoffSeconds);
        protected override TimeSpan MaxBackoff => TimeSpan.FromSeconds(_options.MaxBackoffSeconds);

        protected override async Task RecoverStaleAsync(CancellationToken cancellationToken)
        {
            var (requeued, failed) = await server.RecoverAsync(IndexJobKind.ImageEmbed, _options.StaleJobMinutes, _options.MaxAttempts, cancellationToken);
            if (requeued > 0) _logger.LogWarning("Requeued {Count} stale ImageEmbed job(s)", requeued);
            if (failed > 0) _logger.LogError("Gave up on {Count} ImageEmbed job(s) that stopped the worker {Max} times", failed, _options.MaxAttempts);
        }

        protected override async Task<PollResult> PollAsync(CancellationToken cancellationToken)
        {
            if (!await _outbox.SendAsync(cancellationToken)) return PollResult.Backoff;
            if (await LoadAsync(cancellationToken) is not { } encoder) return PollResult.NoWork;

            var jobs = await server.ClaimAsync(IndexJobKind.ImageEmbed, Math.Max(1, _options.ImageEmbedBatchSize), 0, cancellationToken);
            if (jobs.Count == 0) return PollResult.NoWork;

            foreach (var result in await Task.Run(() => Encode(encoder, jobs), CancellationToken.None)) _outbox.Add(result);
            return await _outbox.SendAsync(CancellationToken.None) ? PollResult.DidWork : PollResult.Backoff;
        }

        /// <summary>The model, retried a while after it couldn't be loaded; until then no jobs are taken.</summary>
        private async Task<PictureEncoder?> LoadAsync(CancellationToken cancellationToken)
        {
            if (_encoder is not null || DateTimeOffset.UtcNow < _nextLoad) return _encoder;
            _nextLoad = DateTimeOffset.UtcNow + Recheck;
            var folder = Path.Combine(AppContext.BaseDirectory, _options.ImageModelFolder);
            try
            {
                _encoder = await PictureEncoder.LoadAsync(folder, _options.ImageEmbedThreads, cancellationToken);
                _logger.LogInformation("Image search model loaded from {Folder}", folder);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                if (_loadError != ex.Message) _logger.LogWarning("Image search is off: {Error}", ex.Message);
                _loadError = ex.Message;
            }
            return _encoder;
        }

        private List<WorkerJobResult> Encode(PictureEncoder encoder, IReadOnlyList<WorkerJob> jobs)
        {
            var results = new List<WorkerJobResult>();
            var readable = new List<WorkerJob>();
            foreach (var job in jobs)
            {
                if (job.PreviewImage is { Length: > 0 }) readable.Add(job);
                else results.Add(Result(job, JobOutcome.Failed, "File has no preview image to read."));
            }
            if (readable.Count == 0) return results;

            try
            {
                var vectors = encoder.Encode([.. readable.Select(j => j.PreviewImage!)]);
                results.AddRange(readable.Select((job, i) => Result(job, JobOutcome.Done, vector: vectors[i])));
            }
            catch (InvalidDataException)
            {
                // One bad preview spoils the batch; read them one by one to find it.
                foreach (var job in readable) results.Add(EncodeOne(encoder, job));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Reading {Count} previews failed; handing them back", readable.Count);
                results.AddRange(readable.Select(job => Result(job, JobOutcome.Returned)));
            }
            return results;
        }

        private WorkerJobResult EncodeOne(PictureEncoder encoder, WorkerJob job)
        {
            try
            {
                return Result(job, JobOutcome.Done, vector: encoder.Encode(job.PreviewImage!));
            }
            catch (InvalidDataException ex)
            {
                _logger.LogWarning("Could not read the preview of {Path}: {Error}", job.Path, ex.Message);
                return Result(job, JobOutcome.Failed, ex.Message);
            }
        }

        private static WorkerJobResult Result(WorkerJob job, JobOutcome outcome, string? error = null, float[]? vector = null) =>
            new(job.Id, outcome, error, null, vector, false);
    }
}
