using System.Net.Http.Headers;
using Microsoft.Extensions.Options;

namespace Nunam.API.Services
{
    public class DocumentPreviewOptions
    {
        public const string SectionName = "DocumentPreview";

        /// <summary>Gotenberg (LibreOffice) base URL; without one, Office documents get no preview.</summary>
        public string? GotenbergUrl { get; set; }

        /// <summary>Larger files aren't converted: the whole file passes through the API for each preview.</summary>
        public long MaxFileBytes { get; set; } = 50L * 1024 * 1024;
    }

    /// <summary>Turns Office documents into PDFs for the preview, keeping no copy of either.</summary>
    public class DocumentConverter(HttpClient http, IOptions<DocumentPreviewOptions> options)
    {
        private static readonly HashSet<string> Convertible = new(StringComparer.OrdinalIgnoreCase)
        {
            ".doc", ".docx", ".docm", ".dotx", ".odt", ".rtf",
            ".xls", ".xlsx", ".xlsm", ".ods",
            ".ppt", ".pptx", ".pptm", ".pps", ".ppsx", ".odp",
        };

        public long MaxFileBytes => options.Value.MaxFileBytes;

        public bool CanConvert(string? extension, long? sizeBytes) =>
            !string.IsNullOrWhiteSpace(options.Value.GotenbergUrl)
            && extension is not null && Convertible.Contains(extension)
            && (sizeBytes ?? 0) <= options.Value.MaxFileBytes;

        /// <summary>The PDF, as a response the caller streams on and disposes.</summary>
        /// <exception cref="HttpRequestException">Gotenberg is unreachable or refused the document.</exception>
        public async Task<HttpResponseMessage> ConvertAsync(Stream document, string extension, CancellationToken cancellationToken)
        {
            using var file = new StreamContent(document);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            // LibreOffice picks its import filter from the extension; the real file name stays here.
            using var form = new MultipartFormDataContent { { file, "files", "document" + extension.ToLowerInvariant() } };

            var url = new Uri(new Uri(options.Value.GotenbergUrl!.TrimEnd('/') + "/"), "forms/libreoffice/convert");
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode) return response;

            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            response.Dispose();
            throw new HttpRequestException($"Gotenberg answered {(int)response.StatusCode}: {detail.Trim()}", null, response.StatusCode);
        }
    }
}
