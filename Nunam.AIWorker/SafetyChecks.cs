using Microsoft.Extensions.Options;
using Nunam.Core.Agents;
using Nunam.Core.AI.Safety;
using Nunam.Core.Entities;

namespace Nunam.AIWorker
{
    /// <summary>The safety check set up in the web UI, fetched again every refresh so changes apply without a restart.</summary>
    public sealed class SafetyChecks(WorkerServer server, IOptions<AIWorkerOptions> options, ILogger<SafetyChecks> logger) : BackgroundService
    {
        private readonly AIWorkerOptions _options = options.Value;
        private WorkerSafetyCheck? _settings;
        private volatile SafetyChecker? _current;

        /// <summary><c>null</c> until the settings were fetched once.</summary>
        public SafetyChecker? Current => _current;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RefreshAsync(stoppingToken);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _options.ProviderRefreshSeconds)), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task RefreshAsync(CancellationToken stoppingToken)
        {
            WorkerSafetyCheck settings;
            try
            {
                settings = await server.SafetyCheckAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not fetch the safety check settings; keeping the current ones");
                return;
            }
            if (settings == _settings) return;

            VisionSafetyClassifier? vision = null;
            if (settings is { Mode: SafetyCheckMode.Vision, VisionBaseUrl: { Length: > 0 } url, VisionModel: { Length: > 0 } model })
            {
                vision = new VisionSafetyClassifier(settings.VisionKind, url, model, TimeSpan.FromSeconds(_options.SafetyCheckTimeoutSeconds));
            }
            // The previous checker isn't disposed: a worker may still be rating with it.
            _current = new SafetyChecker(settings.Mode, vision, Path.Combine(AppContext.BaseDirectory, _options.ModelFolder), logger);
            _settings = settings;
            logger.LogInformation("Safety check: {Mode}{Vision}", settings.Mode,
                vision is null ? "" : $" with {vision.Model}, the local classifier when it fails");
        }
    }
}
