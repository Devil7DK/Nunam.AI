using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.API.Services;
using Nunam.Core.Data;
using Nunam.Core.Files;

namespace Nunam.API.Endpoints
{
    public static class FileEndpoints
    {
        private const int MaxContentChars = 20_000;

        private static readonly FileExtensionContentTypeProvider ContentTypes = CreateContentTypes();

        public static IEndpointRouteBuilder MapFileEndpoints(this IEndpointRouteBuilder app)
        {
            var files = app.MapGroup("/api/files");
            files.MapGet("/{id:guid}", GetFileAsync).WithName("GetFile");
            files.MapGet("/{id:guid}/preview", GetPreviewAsync)
                .WithName("GetPreview")
                .WithSummary("The stored preview image; pass size to get a thumbnail whose longer edge is at most that many pixels.");
            files.MapGet("/{id:guid}/content", GetContentAsync)
                .WithName("GetContent")
                .WithSummary("The file itself, read from its machine; takes a Range. Audio, video and PDFs open inline, the rest downloads, as does everything with download=true.");
            files.MapGet("/{id:guid}/pdf", GetPdfAsync)
                .WithName("GetPdf")
                .WithSummary("An Office document converted to PDF for the preview. Errors are short plain text, since they show in the preview's frame.");
            files.MapGet("/{id:guid}/text", GetTextAsync)
                .WithName("GetText")
                .WithSummary("All the text extracted from the file, as plain text.");
            return app;
        }

        private static async Task<Results<Ok<FileDetails>, NotFound>> GetFileAsync(
            Guid id, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, FileRelay relay, DocumentConverter converter,
            CancellationToken cancellationToken)
        {
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var file = await db.Files
                .Where(f => f.Id == id && (machineIds == null || machineIds.Contains(f.MachineId)))
                .Select(f => new
                {
                    f.Id, f.FileName, f.Path, f.MachineId, Machine = f.Machine.Name, f.FileType, f.MediaType, f.Extension, f.SizeBytes,
                    f.FileCreatedAt, f.FileModifiedAt, f.IndexedAt, f.Description, f.DescriptionModel, f.DescriptionProvider, f.DescribedAt, f.Metadata,
                    Content = f.Content!.Substring(0, MaxContentChars),
                    ContentLength = f.Content == null ? 0 : f.Content.Length,
                    HasPreview = f.PreviewImage != null,
                    HasImageEmbedding = f.ImageEmbedding != null,
                    HasEmbedding = f.Embedding != null,
                    f.Safety,
                    f.SafetySource,
                    f.SafetyScore,
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (file is null) return TypedResults.NotFound();

            var faces = await db.Faces
                .Where(f => f.FileId == id)
                .OrderBy(f => f.X)
                .Select(f => new FileFace(f.Id, f.X, f.Y, f.Width, f.Height, f.PersonId, f.Person == null ? null : f.Person.Name))
                .ToListAsync(cancellationToken);

            return TypedResults.Ok(new FileDetails(
                file.Id, file.FileName, file.Path, file.Machine, file.FileType, file.MediaType, file.Extension, file.SizeBytes,
                file.FileCreatedAt, file.FileModifiedAt, file.IndexedAt, file.Description,
                file.DescriptionModel, file.DescriptionProvider, file.DescribedAt,
                file.Metadata is null ? null : JsonDocument.Parse(file.Metadata).RootElement.Clone(),
                file.Content, file.ContentLength, file.ContentLength > MaxContentChars,
                file.HasPreview, file.HasImageEmbedding, file.HasEmbedding, file.Safety, file.SafetySource, file.SafetyScore, relay.IsServing(file.MachineId),
                relay.IsServing(file.MachineId) && converter.CanConvert(file.Extension, file.SizeBytes), faces));
        }

        private static async Task GetContentAsync(
            Guid id, bool? download, HttpContext http, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            FileRelay relay, CancellationToken cancellationToken)
        {
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var file = await db.Files
                .Where(f => f.Id == id && (machineIds == null || machineIds.Contains(f.MachineId)))
                .Select(f => new { f.MachineId, f.Path, f.FileName, f.MediaType })
                .FirstOrDefaultAsync(cancellationToken);
            if (file is null)
            {
                await TypedResults.NotFound().ExecuteAsync(http);
                return;
            }

            var range = http.Request.GetTypedHeaders().Range is { Unit.Value: "bytes", Ranges.Count: 1 } header ? header.Ranges.First() : null;
            FileChunk first;
            long start;
            try
            {
                start = range?.From ?? 0;
                if (range is { From: null, To: { } suffix })
                {
                    using var probe = await relay.ReadAsync(file.MachineId, file.Path, 0, 0, cancellationToken);
                    start = Math.Max(0, probe.FileLength - suffix);
                }
                var wanted = range is { From: not null, To: { } to } ? Math.Clamp(to - start + 1, 0, FileRelay.ChunkBytes) : FileRelay.ChunkBytes;
                first = await relay.ReadAsync(file.MachineId, file.Path, start, (int)wanted, cancellationToken);
            }
            catch (FileRelayException ex)
            {
                await TypedResults.Problem(ex.Message, statusCode: ex.StatusCode).ExecuteAsync(http);
                return;
            }

            using (first)
            {
                var total = first.FileLength;
                var end = range is { From: not null, To: { } last } ? Math.Min(last, total - 1) : total - 1;
                if (range is not null && (start >= total || end < start))
                {
                    http.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                    http.Response.Headers.ContentRange = $"bytes */{total}";
                    return;
                }

                var contentType = file.MediaType
                    ?? (ContentTypes.TryGetContentType(file.FileName, out var known) ? known : "application/octet-stream");
                var isPdf = contentType == "application/pdf";
                var inline = download != true && (contentType.StartsWith("audio/") || contentType.StartsWith("video/") || isPdf);
                var response = http.Response;
                response.StatusCode = range is null ? StatusCodes.Status200OK : StatusCodes.Status206PartialContent;
                response.ContentType = inline ? contentType : "application/octet-stream";
                response.ContentLength = end - start + 1;
                response.Headers.AcceptRanges = "bytes";
                if (range is not null) response.Headers.ContentRange = $"bytes {start}-{end}/{total}";
                response.Headers.CacheControl = "private, no-store";
                if (inline && isPdf) AllowFraming(response);
                response.Headers.ContentDisposition = new ContentDispositionHeaderValue(inline ? "inline" : "attachment")
                {
                    FileNameStar = file.FileName,
                }.ToString();

                // Past here the status is sent, so a failure can only cut the response short.
                if (!await CopyAsync(first, response.Body, cancellationToken)) { http.Abort(); return; }
                for (var position = start + first.Length; position <= end;)
                {
                    FileChunk next;
                    try
                    {
                        next = await relay.ReadAsync(file.MachineId, file.Path, position, (int)Math.Min(FileRelay.ChunkBytes, end - position + 1), cancellationToken);
                    }
                    catch (FileRelayException)
                    {
                        http.Abort();
                        return;
                    }

                    using (next)
                    {
                        if (next.FileLength != total || next.Length == 0 || !await CopyAsync(next, response.Body, cancellationToken))
                        {
                            http.Abort();
                            return;
                        }
                        position += next.Length;
                    }
                }
            }
        }

        /// <summary>The preview frames PDFs. Browsers show them in their own viewer, so the page itself still loads nothing.</summary>
        private static void AllowFraming(HttpResponse response)
        {
            response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'self'";
            response.Headers.XFrameOptions = "SAMEORIGIN";
        }

        private static async Task GetPdfAsync(
            Guid id, HttpContext http, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, FileRelay relay,
            DocumentConverter converter, ILogger<DocumentConverter> logger, CancellationToken cancellationToken)
        {
            var response = http.Response;
            AllowFraming(response);
            response.Headers.CacheControl = "private, no-store";

            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var file = await db.Files
                .Where(f => f.Id == id && (machineIds == null || machineIds.Contains(f.MachineId)))
                .Select(f => new { f.MachineId, f.Path, f.FileName, f.Extension, f.SizeBytes })
                .FirstOrDefaultAsync(cancellationToken);
            if (file is null || !converter.CanConvert(file.Extension, file.SizeBytes))
            {
                await WriteMessageAsync(response, StatusCodes.Status404NotFound, "This file has no document preview.", cancellationToken);
                return;
            }

            // LibreOffice needs the whole file, so it is gathered in a temporary file that goes away with the request.
            await using var copy = new FileStream(
                Path.Combine(Path.GetTempPath(), "nunam-" + Guid.NewGuid().ToString("n")), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            try
            {
                for (long position = 0, total = long.MaxValue; position < total;)
                {
                    using var chunk = await relay.ReadAsync(file.MachineId, file.Path, position, FileRelay.ChunkBytes, cancellationToken);
                    total = chunk.FileLength;
                    if (total > converter.MaxFileBytes)
                    {
                        await WriteMessageAsync(response, StatusCodes.Status413PayloadTooLarge,
                            $"This file is over {converter.MaxFileBytes / (1024 * 1024)} MB, too large to preview. Download it to open it.", cancellationToken);
                        return;
                    }
                    if ((chunk.Length == 0 && position < total) || !await CopyAsync(chunk, copy, cancellationToken))
                    {
                        await WriteMessageAsync(response, StatusCodes.Status502BadGateway, "The file's machine stopped sending it. Try again.", cancellationToken);
                        return;
                    }
                    position += chunk.Length;
                }
            }
            catch (FileRelayException ex)
            {
                await WriteMessageAsync(response, ex.StatusCode, ex.Message, cancellationToken);
                return;
            }

            copy.Position = 0;
            HttpResponseMessage pdf;
            try
            {
                pdf = await converter.ConvertAsync(copy, file.Extension!, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning(ex, "Couldn't convert {Path} to PDF", file.Path);
                await WriteMessageAsync(response, StatusCodes.Status502BadGateway,
                    "Couldn't make a preview of this document. Download it to open it.", cancellationToken);
                return;
            }

            using (pdf)
            {
                response.ContentType = "application/pdf";
                response.ContentLength = pdf.Content.Headers.ContentLength;
                response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline")
                {
                    FileNameStar = Path.GetFileNameWithoutExtension(file.FileName) + ".pdf",
                }.ToString();
                try
                {
                    await pdf.Content.CopyToAsync(response.Body, cancellationToken);
                }
                catch (IOException)
                {
                    http.Abort();
                }
            }
        }

        private static async Task WriteMessageAsync(HttpResponse response, int statusCode, string message, CancellationToken cancellationToken)
        {
            response.StatusCode = statusCode;
            response.ContentType = "text/plain; charset=utf-8";
            await response.WriteAsync(message, cancellationToken);
        }

        private static async Task<IResult> GetTextAsync(
            Guid id, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var file = await db.Files
                .Where(f => f.Id == id && (machineIds == null || machineIds.Contains(f.MachineId)))
                .Select(f => new { f.Content })
                .FirstOrDefaultAsync(cancellationToken);
            return file is null ? TypedResults.NotFound() : TypedResults.Text(file.Content ?? "", "text/plain; charset=utf-8");
        }

        /// <summary>Passes the chunk on; false when the upload ended early.</summary>
        private static async Task<bool> CopyAsync(FileChunk chunk, Stream destination, CancellationToken cancellationToken)
        {
            var buffer = new byte[81920];
            long copied = 0;
            try
            {
                while (copied < chunk.Length)
                {
                    var read = await chunk.Body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, chunk.Length - copied)), cancellationToken);
                    if (read == 0) return false;
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    copied += read;
                }
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        private static FileExtensionContentTypeProvider CreateContentTypes()
        {
            var provider = new FileExtensionContentTypeProvider();
            provider.Mappings[".mkv"] = "video/x-matroska";
            provider.Mappings[".mka"] = "audio/x-matroska";
            provider.Mappings[".opus"] = "audio/ogg";
            provider.Mappings[".flac"] = "audio/flac";
            provider.Mappings[".m4a"] = "audio/mp4";
            provider.Mappings[".m4v"] = "video/mp4";
            provider.Mappings[".mov"] = "video/quicktime";
            return provider;
        }

        private static async Task<IResult> GetPreviewAsync(
            Guid id, int? size, HttpContext http, ClaimsPrincipal user, MachineScope scope, NunamDbContext db,
            ThumbnailService thumbnails, CancellationToken cancellationToken)
        {
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var visible = db.Files.Where(f => f.Id == id && (machineIds == null || machineIds.Contains(f.MachineId)));
            var file = await visible
                .Where(f => f.PreviewImage != null)
                .Select(f => new { f.Extension, f.LastModified })
                .FirstOrDefaultAsync(cancellationToken);
            if (file is null) return TypedResults.NotFound();

            // no-cache, not max-age: the browser asks again every time, so access taken away ends at once
            // instead of when the cached copy expires. The answer is usually a body-less 304.
            http.Response.Headers.CacheControl = "private, no-cache";
            var version = file.LastModified.UtcTicks;
            var etag = new EntityTagHeaderValue($"\"{version:x}-{size ?? 0}\"");
            if (http.Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(etag, useStrongComparison: false)))
            {
                http.Response.Headers.ETag = etag.ToString();
                return TypedResults.StatusCode(StatusCodes.Status304NotModified);
            }

            var preview = await visible.Select(f => f.PreviewImage).FirstOrDefaultAsync(cancellationToken);
            if (preview is null) return TypedResults.NotFound();

            var image = size is { } edge ? thumbnails.GetThumbnail(id, version, preview, edge) : preview;
            if (image is null) return TypedResults.NotFound();

            return TypedResults.File(image, MediaTypes.Detect(image, file.Extension), entityTag: etag);
        }
    }
}
