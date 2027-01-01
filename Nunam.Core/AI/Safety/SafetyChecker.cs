using Microsoft.Extensions.Logging;
using Nunam.Core.Entities;

namespace Nunam.Core.AI.Safety
{
    /// <summary>
    /// Rates images by <see cref="SafetyCheckMode"/>. In <see cref="SafetyCheckMode.Vision"/> mode the
    /// local classifier answers whenever the vision model fails, so a rating is still recorded; it
    /// says which check gave it.
    /// </summary>
    public sealed class SafetyChecker(SafetyCheckMode mode, VisionSafetyClassifier? vision, string modelCacheFolder, ILogger logger) : IDisposable
    {
        private readonly Lock _gate = new();
        private Task<LocalSafetyClassifier>? _local;

        public SafetyCheckMode Mode => mode;

        /// <summary>Whether this checker can give a vision rating, not only a local one.</summary>
        public bool HasVision => mode == SafetyCheckMode.Vision && vision is not null;

        /// <summary>The vision model that rates images, or <c>local</c> for the local classifier.</summary>
        public string Model => HasVision ? vision!.Model : "local";

        /// <param name="fallBack">Whether the local classifier answers when the vision model fails; without it, the failure is thrown.</param>
        /// <returns><c>null</c> when the mode is <see cref="SafetyCheckMode.Off"/>.</returns>
        public async Task<SafetyVerdict?> CheckAsync(ReadOnlyMemory<byte> image, string mediaType, CancellationToken cancellationToken, bool fallBack = true)
        {
            if (mode == SafetyCheckMode.Off) return null;
            if (HasVision)
            {
                try
                {
                    return await vision!.ClassifyAsync(image, mediaType, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && fallBack)
                {
                    logger.LogWarning(ex, "The vision safety check with {Model} failed; using the local classifier", vision!.Model);
                }
            }
            var local = await LocalAsync().WaitAsync(cancellationToken);
            return local.Classify(image.Span);
        }

        // A failed download is tried again on the next image rather than remembered.
        private Task<LocalSafetyClassifier> LocalAsync()
        {
            lock (_gate)
            {
                if (_local is null || _local.IsFaulted || _local.IsCanceled)
                {
                    _local = LocalSafetyClassifier.LoadAsync(modelCacheFolder, CancellationToken.None);
                }
                return _local;
            }
        }

        public void Dispose()
        {
            vision?.Dispose();
            if (_local is { IsCompletedSuccessfully: true }) _local.Result.Dispose();
        }
    }
}
