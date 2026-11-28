using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Nunam.Core.Entities;
using SkiaSharp;

namespace Nunam.Core.AI.Safety
{
    /// <summary>
    /// Rates nudity with AdamCodd/vit-base-nsfw-detector (ViT-B/16 at 384 px, Apache-2.0), quantized
    /// to 8 bits for the CPU. The model is downloaded once, pinned to a commit and checked by hash.
    /// </summary>
    public sealed class LocalSafetyClassifier : IDisposable
    {
        public const string ModelName = "vit-base-nsfw-detector";
        private const string ModelUrl =
            "https://huggingface.co/AdamCodd/vit-base-nsfw-detector/resolve/8587de998f441aac03fdd57a85d2e4cb808c7d64/onnx/model_quantized.onnx";
        private const string ModelSha256 = "432763a6899ebc418c55f784b98f90565e5fc694c778d2ffcb0294b12f6a7404";
        private const string FileName = "vit-base-nsfw-detector-q8.onnx";
        private const int Size = 384;

        // Probability of "nsfw" at which an image counts as explicit, or as sensitive.
        private const float ExplicitAt = 0.8f;
        private const float SensitiveAt = 0.3f;

        private readonly InferenceSession _session;

        private LocalSafetyClassifier(string modelPath)
        {
            _session = new InferenceSession(modelPath, new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL });
        }

        /// <summary>Loads the model from <paramref name="cacheFolder"/>, downloading it first if it isn't there.</summary>
        public static async Task<LocalSafetyClassifier> LoadAsync(string cacheFolder, CancellationToken cancellationToken)
        {
            var path = Path.Combine(cacheFolder, FileName);
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(cacheFolder);
                var partial = path + ".download";
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
                await using (var source = await http.GetStreamAsync(ModelUrl, cancellationToken))
                await using (var target = File.Create(partial))
                {
                    await source.CopyToAsync(target, cancellationToken);
                }
                string hash;
                await using (var written = File.OpenRead(partial))
                {
                    hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(written, cancellationToken));
                }
                if (hash != ModelSha256)
                {
                    File.Delete(partial);
                    throw new InvalidDataException($"The downloaded safety model has hash {hash}, not {ModelSha256}.");
                }
                File.Move(partial, path, overwrite: true);
            }
            return new LocalSafetyClassifier(path);
        }

        public SafetyVerdict Classify(ReadOnlySpan<byte> image)
        {
            using var decoded = SKBitmap.Decode(image) ?? throw new InvalidDataException("The image could not be decoded.");
            using var resized = decoded.Resize(new SKImageInfo(Size, Size, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear))
                ?? throw new InvalidDataException("The image could not be resized.");

            var tensor = new DenseTensor<float>([1, 3, Size, Size]);
            var pixels = resized.GetPixelSpan();
            for (var y = 0; y < Size; y++)
            {
                for (var x = 0; x < Size; x++)
                {
                    var i = (y * Size + x) * 4;
                    // Scaled to [-1, 1]: the model was trained with mean and std 0.5.
                    tensor[0, 0, y, x] = pixels[i] / 127.5f - 1f;
                    tensor[0, 1, y, x] = pixels[i + 1] / 127.5f - 1f;
                    tensor[0, 2, y, x] = pixels[i + 2] / 127.5f - 1f;
                }
            }

            using var results = _session.Run([NamedOnnxValue.CreateFromTensor("pixel_values", tensor)]);
            var logits = results[0].AsEnumerable<float>().ToArray();
            var nsfw = 1f / (1f + MathF.Exp(logits[0] - logits[1]));
            var safety = nsfw >= ExplicitAt ? ImageSafety.Explicit : nsfw >= SensitiveAt ? ImageSafety.Sensitive : ImageSafety.Safe;
            return new SafetyVerdict(safety, SafetySource.Local, nsfw);
        }

        public void Dispose() => _session.Dispose();
    }
}
