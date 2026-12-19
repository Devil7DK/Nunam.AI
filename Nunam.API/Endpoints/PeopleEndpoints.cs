using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Net.Http.Headers;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using SkiaSharp;

namespace Nunam.API.Endpoints
{
    /// <summary>
    /// People and their faces. People are shared by everyone, but each user sees, names and moves only
    /// faces in files on machines they can search, and a person only through such a face.
    /// </summary>
    public static class PeopleEndpoints
    {
        private const int MaxNameLength = 100;
        private const int MaxPeople = 2000;

        public static IEndpointRouteBuilder MapPeopleEndpoints(this IEndpointRouteBuilder app)
        {
            var people = app.MapGroup("/api/people");
            people.MapGet("/", ListAsync);
            people.MapPut("/{id:guid}", UpdateAsync);
            people.MapPost("/{id:guid}/merge", MergeAsync);

            var faces = app.MapGroup("/api/faces");
            faces.MapPut("/{id:guid}", AssignAsync);
            faces.MapGet("/{id:guid}/image", GetImageAsync)
                .WithSummary("The face cut from its file's preview, square, at most size pixels across.");
            return app;
        }

        private static async Task<IQueryable<Face>> VisibleFacesAsync(ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            return db.Faces.Where(f => machineIds == null || machineIds.Contains(f.File.MachineId));
        }

        private static async Task<List<PersonSummary>> ListAsync(
            bool? hidden, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var visible = await VisibleFacesAsync(user, scope, db, cancellationToken);
            var showHidden = hidden ?? false;
            return await db.People
                .Where(p => p.Hidden == showHidden)
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.Hidden,
                    Faces = visible.Where(f => f.PersonId == p.Id).Select(f => f.FileId).Distinct().Count(),
                    Cover = visible.Where(f => f.PersonId == p.Id)
                        .OrderBy(f => f.File.Safety == ImageSafety.Explicit).ThenByDescending(f => f.Score)
                        .Select(f => new { f.Id, Explicit = f.File.Safety == ImageSafety.Explicit }).FirstOrDefault(),
                })
                .Where(p => p.Faces > 0)
                .OrderBy(p => p.Name == null)
                .ThenByDescending(p => p.Faces)
                .ThenBy(p => p.Name)
                .Take(MaxPeople)
                .Select(p => new PersonSummary(p.Id, p.Name, p.Hidden, p.Faces, p.Cover!.Id, p.Cover.Explicit))
                .ToListAsync(cancellationToken);
        }

        private static async Task<Results<NoContent, NotFound, ValidationProblem, Conflict<PersonSummary>>> UpdateAsync(
            Guid id, PersonUpdate request, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var visible = await VisibleFacesAsync(user, scope, db, cancellationToken);
            if (!await visible.AnyAsync(f => f.PersonId == id, cancellationToken)) return TypedResults.NotFound();
            var person = await db.People.AsTracking().FirstAsync(p => p.Id == id, cancellationToken);

            if (request.Name is not null)
            {
                var name = request.Name.Trim();
                if (name.Length > MaxNameLength)
                {
                    return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"Use at most {MaxNameLength} characters."] });
                }
                if (name.Length > 0)
                {
                    // Two people with one name would make person:Name match both; the client offers to merge.
                    var other = await db.People.Where(p => p.Id != id && p.Name != null && p.Name.ToLower() == name.ToLower())
                        .Select(p => new { p.Id, p.Name, p.Hidden }).FirstOrDefaultAsync(cancellationToken);
                    if (other is not null)
                    {
                        var cover = await visible.Where(f => f.PersonId == other.Id)
                            .OrderBy(f => f.File.Safety == ImageSafety.Explicit).ThenByDescending(f => f.Score)
                            .Select(f => (Guid?)f.Id).FirstOrDefaultAsync(cancellationToken);
                        var count = await visible.Where(f => f.PersonId == other.Id).Select(f => f.FileId).Distinct().CountAsync(cancellationToken);
                        return TypedResults.Conflict(new PersonSummary(other.Id, other.Name, other.Hidden, count, cover ?? Guid.Empty));
                    }
                }
                person.Name = name.Length == 0 ? null : name;
            }
            if (request.Hidden is { } hide) person.Hidden = hide;
            await db.SaveChangesAsync(cancellationToken);
            return TypedResults.NoContent();
        }

        /// <summary>Moves every face of one person into another, then removes the first.</summary>
        private static async Task<Results<NoContent, NotFound, ValidationProblem>> MergeAsync(
            Guid id, PersonMerge request, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (request.Into == id)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["into"] = ["Pick a different person."] });
            }
            var visible = await VisibleFacesAsync(user, scope, db, cancellationToken);
            if (!await visible.AnyAsync(f => f.PersonId == id, cancellationToken)
                || !await visible.AnyAsync(f => f.PersonId == request.Into, cancellationToken))
            {
                return TypedResults.NotFound();
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var source = await db.People.FirstAsync(p => p.Id == id, cancellationToken);
            var target = await db.People.AsTracking().FirstAsync(p => p.Id == request.Into, cancellationToken);
            target.Name ??= source.Name;
            await db.Faces.Where(f => f.PersonId == id).ExecuteUpdateAsync(f => f.SetProperty(x => x.PersonId, request.Into), cancellationToken);
            await db.People.Where(p => p.Id == id).ExecuteDeleteAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return TypedResults.NoContent();
        }

        /// <summary>
        /// Puts a face in a person by hand, which grouping never undoes. A name that no one has yet starts a new
        /// person; a person left with no faces is removed.
        /// </summary>
        private static async Task<Results<Ok<FileFace>, NotFound, ValidationProblem>> AssignAsync(
            Guid id, FaceAssignment request, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var visible = await VisibleFacesAsync(user, scope, db, cancellationToken);
            var face = await visible.AsTracking().FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
            if (face is null) return TypedResults.NotFound();

            Person? person = null;
            if (request.PersonId is { } personId)
            {
                if (!await visible.AnyAsync(f => f.PersonId == personId, cancellationToken)) return TypedResults.NotFound();
                person = await db.People.FirstAsync(p => p.Id == personId, cancellationToken);
            }
            else if (request.Name?.Trim() is { Length: > 0 } name)
            {
                if (name.Length > MaxNameLength)
                {
                    return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"Use at most {MaxNameLength} characters."] });
                }
                person = await db.People.FirstOrDefaultAsync(p => p.Name != null && p.Name.ToLower() == name.ToLower(), cancellationToken);
                if (person is null)
                {
                    person = new Person { Name = name };
                    db.People.Add(person);
                }
            }

            var previous = face.PersonId;
            face.PersonId = person?.Id;
            face.AssignedByUser = true;
            await db.SaveChangesAsync(cancellationToken);
            if (previous is { } left && previous != face.PersonId)
            {
                await db.People.Where(p => p.Id == left && !p.Faces.Any()).ExecuteDeleteAsync(cancellationToken);
            }
            return TypedResults.Ok(new FileFace(face.Id, face.X, face.Y, face.Width, face.Height, person?.Id, person?.Name));
        }

        private static async Task<IResult> GetImageAsync(
            Guid id, int? size, HttpContext http, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, IMemoryCache cache,
            CancellationToken cancellationToken)
        {
            var visible = await VisibleFacesAsync(user, scope, db, cancellationToken);
            var face = await visible
                .Select(f => new { f.Id, f.FileId, f.X, f.Y, f.Width, f.Height, f.LastModified, FileModified = f.File.LastModified })
                .FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
            if (face is null) return TypedResults.NotFound();

            var edge = Math.Clamp(size ?? 160, 32, 512);
            // Revalidated every time, so access taken away ends at once; usually a body-less 304.
            http.Response.Headers.CacheControl = "private, no-cache";
            var etag = new EntityTagHeaderValue($"\"{face.LastModified.UtcTicks ^ face.FileModified.UtcTicks:x}-{edge}\"");
            if (http.Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(etag, useStrongComparison: false)))
            {
                http.Response.Headers.ETag = etag.ToString();
                return TypedResults.StatusCode(StatusCodes.Status304NotModified);
            }

            var image = await cache.GetOrCreateAsync((face.Id, etag.Tag.Value, "face"), async entry =>
            {
                var preview = await db.Files.Where(f => f.Id == face.FileId).Select(f => f.PreviewImage).FirstOrDefaultAsync(cancellationToken);
                var crop = preview is null ? null : Crop(preview, face.X, face.Y, face.Width, face.Height, edge);
                entry.Size = crop?.Length ?? 1;
                entry.SlidingExpiration = TimeSpan.FromHours(1);
                return crop;
            });
            return image is null ? TypedResults.NotFound() : TypedResults.File(image, "image/jpeg", entityTag: etag);
        }

        /// <summary>A square around the face with some room to spare, so it reads as a portrait.</summary>
        private static byte[]? Crop(byte[] preview, float x, float y, float width, float height, int edge)
        {
            using var bitmap = SKBitmap.Decode(preview);
            if (bitmap is null) return null;
            var side = Math.Max(width * bitmap.Width, height * bitmap.Height) * 1.5f;
            side = Math.Min(side, Math.Min(bitmap.Width, bitmap.Height));
            var cx = (x + width / 2) * bitmap.Width;
            var cy = (y + height / 2) * bitmap.Height;
            var left = Math.Clamp(cx - side / 2, 0, bitmap.Width - side);
            var top = Math.Clamp(cy - side / 2, 0, bitmap.Height - side);

            var target = Math.Min(edge, (int)side);
            using var surface = SKSurface.Create(new SKImageInfo(target, target));
            using (var source = SKImage.FromBitmap(bitmap))
            {
                surface.Canvas.DrawImage(source, new SKRect(left, top, left + side, top + side), new SKRect(0, 0, target, target),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
            using var snapshot = surface.Snapshot();
            using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, 85);
            return data.ToArray();
        }
    }
}
