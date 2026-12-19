using MimeDetective;
using Nunam.Core.Entities;

namespace Nunam.Indexer.Parsing
{
    /// <summary>A file's coarse type, and the audio or video format its contents show, if any.</summary>
    public record FileDetection(FileType Type, string? MediaType);

    /// <summary>
    /// Classifies a file into a coarse <see cref="FileType"/>. Uses the extension first (cheap and
    /// usually right); for unknown extensions it falls back to magic-byte sniffing via MimeDetective, and
    /// takes a file with no recognizable signature for a document when it reads as UTF-8 text.
    /// Registered as a singleton because building the content inspector is comparatively expensive.
    /// </summary>
    public class FileTypeDetector(ILogger<FileTypeDetector> logger)
    {
        private readonly IContentInspector _inspector = new ContentInspectorBuilder
        {
            Definitions = MimeDetective.Definitions.DefaultDefinitions.All(),
        }.Build();

        private const int HeaderBytes = 16 * 1024;

        private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic" };

        private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus" };

        private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".flv", ".m4v", ".mpg", ".mpeg" };

        private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".markdown", ".log", ".json", ".xml", ".yaml", ".yml", ".csv", ".tsv",
            ".html", ".htm", ".css", ".js", ".ts", ".jsx", ".tsx", ".cs", ".java", ".py", ".go",
            ".rs", ".rb", ".php", ".c", ".cpp", ".h", ".hpp", ".sh", ".ps1", ".bat", ".sql",
            ".ini", ".cfg", ".conf", ".toml", ".pdf", ".doc", ".docx", ".xls", ".xlsx",
            ".ppt", ".pptx", ".rtf", ".odt", ".ods", ".odp",
        };

        /// <summary>Whether the extension alone decides the file's type.</summary>
        public static bool IsKnownExtension(string extension) =>
            ImageExtensions.Contains(extension) || AudioExtensions.Contains(extension)
            || VideoExtensions.Contains(extension) || DocumentExtensions.Contains(extension);

        public FileDetection Detect(FileInfo file)
        {
            var ext = file.Extension;

            if (ImageExtensions.Contains(ext)) return new(FileType.Image, null);
            if (AudioExtensions.Contains(ext) || VideoExtensions.Contains(ext))
            {
                // The extension picks the type; the contents say what a browser has to play.
                var type = AudioExtensions.Contains(ext) ? FileType.Audio : FileType.Video;
                return new(type, MediaTypeOf(Sniff(file)));
            }
            if (DocumentExtensions.Contains(ext)) return new(FileType.Document, null);

            return DetectByContent(file);
        }

        private FileDetection DetectByContent(FileInfo file)
        {
            var mime = Sniff(file);
            // A Dockerfile's leading "FROM" passes for an email header.
            if (string.IsNullOrEmpty(mime) || mime.StartsWith("message/", StringComparison.OrdinalIgnoreCase))
            {
                return new(TextSniffer.LooksLikeText(file.FullName) ? FileType.Document : FileType.Other, null);
            }

            if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return new(FileType.Image, null);
            if (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) return new(FileType.Audio, MediaTypeOf(mime));
            if (mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) return new(FileType.Video, MediaTypeOf(mime));
            if (mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) return new(FileType.Document, null);

            return mime switch
            {
                "application/pdf" or "application/msword" or "application/rtf" => new(FileType.Document, null),
                _ => new(FileType.Other, null),
            };
        }

        private string? Sniff(FileInfo file)
        {
            try
            {
                var header = new byte[HeaderBytes];
                int read;
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                {
                    read = stream.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false);
                }
                if (read == 0) return null;
                var sample = header.AsSpan(0, read);
                return Matroska(sample) ?? Ogg(sample) ?? _inspector.Inspect(sample.ToArray()).ByMimeType().FirstOrDefault()?.MimeType;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Content sniffing failed for {Path}", file.FullName);
                return null;
            }
        }

        /// <summary>MimeDetective has no signature for WebM or Matroska: an EBML header naming its doc type.</summary>
        private static string? Matroska(ReadOnlySpan<byte> sample)
        {
            if (!sample.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3])) return null;
            var head = sample[..Math.Min(sample.Length, 64)];
            if (head.IndexOf("webm"u8) >= 0) return "video/webm";
            if (head.IndexOf("matroska"u8) >= 0) return "video/x-matroska";
            return null;
        }

        /// <summary>Nor for Ogg, whose first page names the codec of its first stream.</summary>
        private static string? Ogg(ReadOnlySpan<byte> sample)
        {
            if (!sample.StartsWith("OggS"u8)) return null;
            var head = sample[..Math.Min(sample.Length, 128)];
            return head.IndexOf("theora"u8) >= 0 ? "video/ogg" : "audio/ogg";
        }

        private static string? MediaTypeOf(string? mime) =>
            mime is not null && (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) || mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                ? mime.ToLowerInvariant()
                : null;
    }
}
