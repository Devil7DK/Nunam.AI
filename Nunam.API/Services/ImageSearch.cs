using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Nunam.Core.AI.Images;

namespace Nunam.API.Services
{
    public class ImageSearchOptions
    {
        public const string SectionName = "ImageSearch";

        /// <summary>Holds SigLIP's vision and text models and tokenizer; relative to the API's own folder.</summary>
        public string ModelFolder { get; set; } = "models";

        /// <summary>CPU threads each model may use, so a picture search doesn't take every core from other requests.</summary>
        public int Threads { get; set; } = 2;

        /// <summary>How long an uploaded picture can be searched with, from its last use.</summary>
        public int PictureMinutes { get; set; } = 60;
    }

    public class ImageSearchUnavailableException(string message) : Exception(message);

    /// <summary>
    /// Reads pictures and words for image search with SigLIP, in the API itself so a search doesn't wait on
    /// the AI worker. Uploaded pictures aren't kept, only their vectors, in memory under an unguessable token.
    /// </summary>
    public sealed class ImageSearch(IOptions<ImageSearchOptions> options, IMemoryCache cache, ILogger<ImageSearch> logger) : IDisposable
    {
        public const int MaxPictureBytes = 20 * 1024 * 1024;
        private static readonly TimeSpan Retry = TimeSpan.FromMinutes(5);

        private readonly ImageSearchOptions _options = options.Value;
        private readonly SemaphoreSlim _loading = new(1, 1);
        private PictureEncoder? _pictures;
        private WordEncoder? _words;
        private DateTimeOffset _nextLoad = DateTimeOffset.MinValue;

        /// <summary>Why the models couldn't be loaded; <c>null</c> once they are, or before the first try.</summary>
        public string? Error { get; private set; }

        /// <summary>Loads the models on first use, and again a while after a failure.</summary>
        public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
        {
            if (_words is not null || DateTimeOffset.UtcNow < _nextLoad) return;
            await _loading.WaitAsync(cancellationToken);
            try
            {
                if (_words is not null || DateTimeOffset.UtcNow < _nextLoad) return;
                _nextLoad = DateTimeOffset.UtcNow + Retry;
                var folder = Path.Combine(AppContext.BaseDirectory, _options.ModelFolder);
                try
                {
                    _pictures ??= await PictureEncoder.LoadAsync(folder, _options.Threads, cancellationToken);
                    _words = await WordEncoder.LoadAsync(folder, _options.Threads, cancellationToken);
                    Error = null;
                    logger.LogInformation("Image search models loaded from {Folder}", folder);
                }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
                {
                    if (Error != ex.Message) logger.LogWarning("Image search can't read pictures or words: {Error}", ex.Message);
                    Error = ex.Message;
                }
            }
            finally
            {
                _loading.Release();
            }
        }

        /// <summary>The words' vector, or <c>null</c> when the models aren't here; search goes on without it.</summary>
        public async Task<float[]?> TryEmbedTextAsync(string text, CancellationToken cancellationToken)
        {
            await EnsureLoadedAsync(cancellationToken);
            if (_words is not { } words) return null;
            return await cache.GetOrCreateAsync(("siglip-words", text), entry =>
            {
                entry.Size = ImageModel.Dimensions * sizeof(float);
                entry.SlidingExpiration = TimeSpan.FromMinutes(30);
                return Task.Run(() => words.Encode(text), cancellationToken);
            });
        }

        /// <summary>Reads the picture and returns a token to search with it by.</summary>
        /// <exception cref="InvalidDataException">The picture can't be read.</exception>
        /// <exception cref="ImageSearchUnavailableException">The models aren't here.</exception>
        public async Task<string> RememberPictureAsync(byte[] picture, CancellationToken cancellationToken)
        {
            await EnsureLoadedAsync(cancellationToken);
            if (_pictures is not { } pictures)
            {
                throw new ImageSearchUnavailableException("Searching with a picture isn't set up on this server: " + (Error ?? "its model isn't loaded."));
            }
            var vector = await Task.Run(() => pictures.Encode(picture), cancellationToken);
            var token = Base64Url(RandomNumberGenerator.GetBytes(16));
            cache.Set(("siglip-picture", token), vector, new MemoryCacheEntryOptions
            {
                Size = ImageModel.Dimensions * sizeof(float),
                SlidingExpiration = TimeSpan.FromMinutes(_options.PictureMinutes),
            });
            return token;
        }

        /// <summary>An uploaded picture's vector, or <c>null</c> once it has expired.</summary>
        public float[]? Recall(string token) => cache.Get<float[]>(("siglip-picture", token));

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public void Dispose()
        {
            _pictures?.Dispose();
            _words?.Dispose();
            _loading.Dispose();
        }
    }
}
