using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;
using SkiaSharp;

namespace Nunam.Core.AI.Images
{
    /// <summary>
    /// Google's SigLIP base (patch 16, 224 px; Apache-2.0) as ONNX, from Xenova/siglip-base-patch16-224:
    /// pictures and words become 768-number vectors on one scale, so a picture can be compared with
    /// pictures and with words. The 8-bit models take about 50 ms a picture on a desktop CPU.
    /// </summary>
    public static partial class ImageModel
    {
        public const int Dimensions = 768;

        public const string VisionFile = "siglip-vision-q8.onnx";
        public const string TextFile = "siglip-text-q8.onnx";
        public const string TokenizerFile = "siglip-tokenizer.json";

        // The pre- and post-processing below fit these exact files, so others are refused.
        internal const string VisionSha256 = "ef14a954f3d57e1806666432bd9785004c1dc27100aa260eee0cb0f10a5de058";
        internal const string TextSha256 = "ad0329b1f35acc66d8953ff2559ce358da8eb0a7011794cf951523d63a4dbce2";
        internal const string TokenizerSha256 = "4a17c975210be5ab4c36b47d8dae4eefb866dbfb1e676e394aad85dc30a3ae08";

        internal static async Task<InferenceSession> LoadAsync(string folder, string file, string sha256, int threads, CancellationToken cancellationToken)
        {
            var path = Path.Combine(folder, file);
            await CheckAsync(path, sha256, cancellationToken);
            var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            if (threads > 0) options.IntraOpNumThreads = threads;
            return new InferenceSession(path, options);
        }

        internal static async Task CheckAsync(string path, string sha256, CancellationToken cancellationToken)
        {
            if (!File.Exists(path)) throw new FileNotFoundException($"{Path.GetFileName(path)} isn't in {Path.GetDirectoryName(path)}.", path);
            await using var file = File.OpenRead(path);
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
            if (hash != sha256) throw new InvalidDataException($"{Path.GetFileName(path)} has hash {hash}, not the expected {sha256}.");
        }

        internal static float[] Normalized(ReadOnlySpan<float> vector)
        {
            var length = 0.0;
            foreach (var v in vector) length += v * v;
            var scale = length > 0 ? (float)(1 / Math.Sqrt(length)) : 0;
            var result = new float[vector.Length];
            for (var i = 0; i < vector.Length; i++) result[i] = vector[i] * scale;
            return result;
        }
    }

    /// <summary>Turns pictures into SigLIP vectors.</summary>
    public sealed class PictureEncoder : IDisposable
    {
        private const int Size = 224;
        private const long MaxPixels = 100_000_000;
        private readonly InferenceSession _session;

        private PictureEncoder(InferenceSession session) => _session = session;

        /// <exception cref="FileNotFoundException">The model file is missing.</exception>
        /// <exception cref="InvalidDataException">The model file isn't the expected one.</exception>
        public static async Task<PictureEncoder> LoadAsync(string folder, int threads, CancellationToken cancellationToken) =>
            new(await ImageModel.LoadAsync(folder, ImageModel.VisionFile, ImageModel.VisionSha256, threads, cancellationToken));

        /// <summary>The picture's normalised vector.</summary>
        /// <exception cref="InvalidDataException">The picture can't be decoded.</exception>
        public float[] Encode(ReadOnlySpan<byte> picture) => Encode([picture.ToArray()])[0];

        /// <summary>Several pictures in one run, which is faster than one at a time.</summary>
        /// <exception cref="InvalidDataException">A picture can't be decoded.</exception>
        public float[][] Encode(IReadOnlyList<byte[]> pictures)
        {
            var input = new DenseTensor<float>([pictures.Count, 3, Size, Size]);
            for (var n = 0; n < pictures.Count; n++) Fill(input, n, pictures[n]);

            using var results = _session.Run([NamedOnnxValue.CreateFromTensor("pixel_values", input)]);
            var pooled = results.First(r => r.Name == "pooler_output").AsTensor<float>().ToArray();
            return [.. Enumerable.Range(0, pictures.Count)
                .Select(n => ImageModel.Normalized(pooled.AsSpan(n * ImageModel.Dimensions, ImageModel.Dimensions)))];
        }

        /// <summary>Squashed to 224 px square without cropping, on white, scaled to -1..1, as SigLIP was trained.</summary>
        private static void Fill(DenseTensor<float> input, int n, byte[] picture)
        {
            using var codec = SKCodec.Create(new SKMemoryStream(picture))
                ?? throw new InvalidDataException("The picture can't be read.");
            if ((long)codec.Info.Width * codec.Info.Height > MaxPixels) throw new InvalidDataException("The picture is too large to read.");
            // JPEGs decode straight to a fraction of their size, which saves most of the memory and time.
            var scale = Math.Min(1f, Size * 2f / Math.Min(codec.Info.Width, codec.Info.Height));
            var dimensions = codec.GetScaledDimensions(scale);
            using var decoded = new SKBitmap(new SKImageInfo(dimensions.Width, dimensions.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (codec.GetPixels(decoded.Info, decoded.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                throw new InvalidDataException("The picture can't be read.");
            }

            using var square = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            using (var canvas = new SKCanvas(square))
            {
                canvas.Clear(SKColors.White);
                // Phones store pictures sideways and say how to turn them; previews are already upright.
                canvas.SetMatrix(Orientation(codec.EncodedOrigin, Size, Size));
                // Like Pillow's bicubic resize, which SigLIP was trained with: averaged down to twice the size
                // (a cubic sample of a picture seven times larger skips most of its pixels), then cubic.
                using var halfway = decoded.Resize(new SKImageInfo(Size * 2, Size * 2), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    ?? throw new InvalidDataException("The picture can't be read.");
                using var image = SKImage.FromBitmap(halfway);
                canvas.DrawImage(image, new SKRect(0, 0, halfway.Width, halfway.Height), new SKRect(0, 0, Size, Size),
                    new SKSamplingOptions(SKCubicResampler.CatmullRom));
            }

            var bytes = square.GetPixelSpan();
            for (var y = 0; y < Size; y++)
            {
                for (var x = 0; x < Size; x++)
                {
                    var i = (y * Size + x) * 4;
                    input[n, 0, y, x] = bytes[i] / 127.5f - 1;
                    input[n, 1, y, x] = bytes[i + 1] / 127.5f - 1;
                    input[n, 2, y, x] = bytes[i + 2] / 127.5f - 1;
                }
            }
        }

        /// <summary>Maps the stored picture onto the square the way its EXIF orientation says to show it.</summary>
        private static SKMatrix Orientation(SKEncodedOrigin origin, float w, float h) => origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
            _ => SKMatrix.Identity,
        };

        public void Dispose() => _session.Dispose();
    }

    /// <summary>Turns words into SigLIP vectors, to compare with pictures.</summary>
    public sealed partial class WordEncoder : IDisposable
    {
        private const int Length = 64;
        private const long EndOfText = 1;
        private readonly InferenceSession _session;
        private readonly Tokenizer _tokenizer;

        private WordEncoder(InferenceSession session, Tokenizer tokenizer)
        {
            _session = session;
            _tokenizer = tokenizer;
        }

        /// <exception cref="FileNotFoundException">A model file is missing.</exception>
        /// <exception cref="InvalidDataException">A model file isn't the expected one.</exception>
        public static async Task<WordEncoder> LoadAsync(string folder, int threads, CancellationToken cancellationToken)
        {
            var tokenizerPath = Path.Combine(folder, ImageModel.TokenizerFile);
            await ImageModel.CheckAsync(tokenizerPath, ImageModel.TokenizerSha256, cancellationToken);
            Tokenizer tokenizer;
            // Microsoft.ML.Tokenizers can't read this model's spiece.model, only its tokenizer.json.
            await using (var json = File.OpenRead(tokenizerPath))
            {
                tokenizer = SentencePieceTokenizer.CreateFromTokenizerJson(json, addBeginningOfSentence: false, addEndOfSentence: true);
            }
            return new WordEncoder(await ImageModel.LoadAsync(folder, ImageModel.TextFile, ImageModel.TextSha256, threads, cancellationToken), tokenizer);
        }

        /// <summary>The words' normalised vector.</summary>
        public float[] Encode(string text)
        {
            var ids = _tokenizer.EncodeToIds(Canonical(text)).Select(i => (long)i).ToList();
            if (ids.Count > Length) ids = [.. ids.Take(Length - 1), EndOfText];
            // The model reads the last position, so the padding must be there; SigLIP pads with the end token.
            while (ids.Count < Length) ids.Add(EndOfText);

            var input = new DenseTensor<long>(ids.ToArray(), [1, Length]);
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor("input_ids", input)]);
            return ImageModel.Normalized(results.First(r => r.Name == "pooler_output").AsTensor<float>().ToArray());
        }

        /// <summary>SigLIP's own clean-up, which tokenizer.json leaves out: lower case, no ASCII punctuation, single spaces.</summary>
        private static string Canonical(string text)
        {
            var kept = new StringBuilder(text.Length);
            foreach (var c in text.ToLowerInvariant())
            {
                if (c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c))) continue;
                kept.Append(c);
            }
            return Spaces().Replace(kept.ToString(), " ").Trim();
        }

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();

        public void Dispose() => _session.Dispose();
    }
}
