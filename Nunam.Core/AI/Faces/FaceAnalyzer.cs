using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Nunam.Core.AI.Faces
{
    /// <summary>A face in an image: its box as fractions of the image's size, and its normalised 512-number fingerprint.</summary>
    public sealed record FaceFinding(float X, float Y, float Width, float Height, float Score, float[] Embedding);

    /// <summary>
    /// Finds faces with InsightFace's SCRFD (<c>det_10g.onnx</c>) and fingerprints them with ArcFace
    /// (<c>w600k_r50.onnx</c>), both from the buffalo_l pack. Their licence allows non-commercial research
    /// use only, so they don't ship with Nunam: the server's owner puts them in the model folder.
    /// </summary>
    public sealed class FaceAnalyzer : IDisposable
    {
        public const string DetectorFile = "det_10g.onnx";
        public const string RecognizerFile = "w600k_r50.onnx";

        // The decoding below depends on these exact models' outputs, so other files are refused.
        private const string DetectorSha256 = "5838f7fe053675b1c7a08b633df49e7af5495cee0493c7dcf6697200b85b5b91";
        private const string RecognizerSha256 = "4c06341c33c2ca1f86781dab0e829f88ad5b64be9fba56e56bc9ebdefc619e43";

        private const int DetectSize = 640;
        private const float NmsOverlap = 0.4f;
        private static readonly int[] Strides = [8, 16, 32];
        private const int AnchorsPerCell = 2;

        private const int AlignSize = 112;

        /// <summary>Where ArcFace expects the eyes, nose tip and mouth corners in its 112 px input.</summary>
        private static readonly (float X, float Y)[] AlignTemplate =
        [
            (38.2946f, 51.6963f), (73.5318f, 51.5014f), (56.0252f, 71.7366f), (41.5493f, 92.3655f), (70.7299f, 92.2041f),
        ];

        private readonly InferenceSession _detector;
        private readonly InferenceSession _recognizer;
        private readonly string _detectorInput;
        private readonly string _recognizerInput;

        private FaceAnalyzer(InferenceSession detector, InferenceSession recognizer)
        {
            _detector = detector;
            _recognizer = recognizer;
            _detectorInput = detector.InputMetadata.Keys.First();
            _recognizerInput = recognizer.InputMetadata.Keys.First();
        }

        /// <summary>Loads both models from <paramref name="folder"/>.</summary>
        /// <exception cref="FileNotFoundException">A model file is missing.</exception>
        /// <exception cref="InvalidDataException">A model file isn't the expected buffalo_l one.</exception>
        public static async Task<FaceAnalyzer> LoadAsync(string folder, CancellationToken cancellationToken)
        {
            var detector = Path.Combine(folder, DetectorFile);
            var recognizer = Path.Combine(folder, RecognizerFile);
            await CheckAsync(detector, DetectorSha256, cancellationToken);
            await CheckAsync(recognizer, RecognizerSha256, cancellationToken);

            var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            return new FaceAnalyzer(new InferenceSession(detector, options), new InferenceSession(recognizer, options));
        }

        private static async Task CheckAsync(string path, string sha256, CancellationToken cancellationToken)
        {
            if (!File.Exists(path)) throw new FileNotFoundException($"{Path.GetFileName(path)} isn't in {Path.GetDirectoryName(path)}.", path);
            await using var file = File.OpenRead(path);
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
            if (hash != sha256)
            {
                throw new InvalidDataException($"{Path.GetFileName(path)} has hash {hash}, not buffalo_l's {sha256}.");
            }
        }

        /// <param name="minScore">Detections the detector is less sure of are dropped.</param>
        /// <param name="minPixels">Faces narrower than this in the image are dropped: too small to tell people apart.</param>
        /// <exception cref="InvalidDataException">The image can't be decoded.</exception>
        public IReadOnlyList<FaceFinding> Analyze(ReadOnlySpan<byte> image, float minScore, int minPixels)
        {
            using var bitmap = SKBitmap.Decode(image) ?? throw new InvalidDataException("The image could not be decoded.");
            using var rgba = bitmap.ColorType == SKColorType.Rgba8888 ? null : bitmap.Copy(SKColorType.Rgba8888);
            var source = rgba ?? bitmap;

            var findings = new List<FaceFinding>();
            foreach (var face in Detect(source, minScore))
            {
                if (face.Width < minPixels || face.Height < minPixels) continue;
                findings.Add(new FaceFinding(
                    face.Left / source.Width, face.Top / source.Height, face.Width / source.Width, face.Height / source.Height,
                    face.Score, Embed(source, face.Landmarks)));
            }
            return findings;
        }

        private sealed record Detection(float Left, float Top, float Right, float Bottom, float Score, (float X, float Y)[] Landmarks)
        {
            public float Width => Right - Left;
            public float Height => Bottom - Top;
        }

        private List<Detection> Detect(SKBitmap image, float minScore)
        {
            // Scaled to fit 640×640 at the top left, the rest black, as SCRFD was run in training.
            var scale = Math.Min((float)DetectSize / image.Width, (float)DetectSize / image.Height);
            var width = Math.Max(1, (int)(image.Width * scale));
            var height = Math.Max(1, (int)(image.Height * scale));
            using var resized = image.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear))
                ?? throw new InvalidDataException("The image could not be resized.");

            var input = new DenseTensor<float>([1, 3, DetectSize, DetectSize]);
            var pixels = resized.GetPixelSpan();
            for (var y = 0; y < DetectSize; y++)
            {
                for (var x = 0; x < DetectSize; x++)
                {
                    if (x >= width || y >= height)
                    {
                        input[0, 0, y, x] = input[0, 1, y, x] = input[0, 2, y, x] = -127.5f / 128f;
                        continue;
                    }
                    var i = (y * width + x) * 4;
                    input[0, 0, y, x] = (pixels[i] - 127.5f) / 128f;
                    input[0, 1, y, x] = (pixels[i + 1] - 127.5f) / 128f;
                    input[0, 2, y, x] = (pixels[i + 2] - 127.5f) / 128f;
                }
            }

            using var outputs = _detector.Run([NamedOnnxValue.CreateFromTensor(_detectorInput, input)]);
            // Nine outputs: scores, box distances and landmark offsets, each for strides 8, 16 and 32.
            var values = outputs.Select(o => o.AsEnumerable<float>().ToArray()).ToArray();

            var found = new List<Detection>();
            for (var s = 0; s < Strides.Length; s++)
            {
                var stride = Strides[s];
                var scores = values[s];
                var boxes = values[s + Strides.Length];
                var points = values[s + Strides.Length * 2];
                var cells = DetectSize / stride;
                for (var a = 0; a < scores.Length; a++)
                {
                    if (scores[a] < minScore) continue;
                    var cell = a / AnchorsPerCell;
                    var cx = cell % cells * stride;
                    var cy = cell / cells * stride;
                    var landmarks = new (float X, float Y)[5];
                    for (var k = 0; k < 5; k++)
                    {
                        landmarks[k] = ((cx + points[a * 10 + k * 2] * stride) / scale, (cy + points[a * 10 + k * 2 + 1] * stride) / scale);
                    }
                    found.Add(new Detection(
                        Math.Max(0, (cx - boxes[a * 4] * stride) / scale),
                        Math.Max(0, (cy - boxes[a * 4 + 1] * stride) / scale),
                        Math.Min(image.Width, (cx + boxes[a * 4 + 2] * stride) / scale),
                        Math.Min(image.Height, (cy + boxes[a * 4 + 3] * stride) / scale),
                        scores[a], landmarks));
                }
            }
            return Suppress(found);
        }

        /// <summary>Keeps the best of each set of overlapping boxes.</summary>
        private static List<Detection> Suppress(List<Detection> detections)
        {
            var kept = new List<Detection>();
            foreach (var d in detections.OrderByDescending(d => d.Score))
            {
                if (kept.All(k => Overlap(k, d) <= NmsOverlap)) kept.Add(d);
            }
            return kept;
        }

        private static float Overlap(Detection a, Detection b)
        {
            var w = Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left));
            var h = Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));
            var shared = w * h;
            return shared / (a.Width * a.Height + b.Width * b.Height - shared);
        }

        private float[] Embed(SKBitmap image, (float X, float Y)[] landmarks)
        {
            using var aligned = new SKBitmap(new SKImageInfo(AlignSize, AlignSize, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            using (var canvas = new SKCanvas(aligned))
            using (var source = SKImage.FromBitmap(image))
            {
                canvas.Clear(SKColors.Black);
                canvas.SetMatrix(Similarity(landmarks, AlignTemplate));
                canvas.DrawImage(source, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
            }

            var input = new DenseTensor<float>([1, 3, AlignSize, AlignSize]);
            var pixels = aligned.GetPixelSpan();
            for (var y = 0; y < AlignSize; y++)
            {
                for (var x = 0; x < AlignSize; x++)
                {
                    var i = (y * AlignSize + x) * 4;
                    input[0, 0, y, x] = (pixels[i] - 127.5f) / 127.5f;
                    input[0, 1, y, x] = (pixels[i + 1] - 127.5f) / 127.5f;
                    input[0, 2, y, x] = (pixels[i + 2] - 127.5f) / 127.5f;
                }
            }

            using var outputs = _recognizer.Run([NamedOnnxValue.CreateFromTensor(_recognizerInput, input)]);
            var embedding = outputs[0].AsEnumerable<float>().ToArray();
            var length = MathF.Sqrt(embedding.Sum(v => v * v));
            for (var i = 0; i < embedding.Length; i++) embedding[i] /= length;
            return embedding;
        }

        /// <summary>The rotation, uniform scale and shift that best moves <paramref name="from"/> onto <paramref name="to"/> (least squares).</summary>
        private static SKMatrix Similarity((float X, float Y)[] from, (float X, float Y)[] to)
        {
            float fx = from.Average(p => p.X), fy = from.Average(p => p.Y), tx = to.Average(p => p.X), ty = to.Average(p => p.Y);
            float dot = 0, cross = 0, norm = 0;
            for (var i = 0; i < from.Length; i++)
            {
                float x = from[i].X - fx, y = from[i].Y - fy, u = to[i].X - tx, v = to[i].Y - ty;
                dot += x * u + y * v;
                cross += x * v - y * u;
                norm += x * x + y * y;
            }
            float a = dot / norm, b = cross / norm;
            return new SKMatrix(a, -b, tx - (a * fx - b * fy), b, a, ty - (b * fx + a * fy), 0, 0, 1);
        }

        public void Dispose()
        {
            _detector.Dispose();
            _recognizer.Dispose();
        }
    }
}
