using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nunam.Core.AI.Faces;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace Nunam.API.Services
{
    public class FaceOptions
    {
        public const string SectionName = "Faces";

        /// <summary>
        /// Cosine distance under which two faces count as the same person. ArcFace puts photos of one person
        /// around 0.1 to 0.5 apart and different people above 0.6.
        /// </summary>
        public double MatchDistance { get; set; } = 0.5;

        /// <summary>Matching faces needed before they become a person of their own; fewer stay ungrouped.</summary>
        public int MinFaces { get; set; } = 3;
    }

    /// <summary>What the AI worker last said about its face models; kept in memory, so unknown until it reports after a restart.</summary>
    public sealed class FaceWorkerStatus
    {
        private volatile Report? _last;

        public sealed record Report(DateTimeOffset At, string? Error);

        public Report? Last => _last;

        public void Set(string? error) => _last = new Report(DateTimeOffset.UtcNow, error);
    }

    /// <summary>Stores the faces found in a file and puts each in a person.</summary>
    public sealed class FaceGrouping(NunamDbContext db, IOptions<FaceOptions> options)
    {
        private const int Neighbours = 20;
        private readonly FaceOptions _options = options.Value;

        /// <summary>
        /// Replaces the file's faces with <paramref name="found"/>, all ungrouped. Saved with the caller's next
        /// <c>SaveChanges</c>; call <see cref="GroupAsync"/> with the result after that.
        /// </summary>
        public async Task<List<Face>> ReplaceAsync(IndexedFile file, IReadOnlyList<FaceFinding> found, CancellationToken cancellationToken)
        {
            await db.Faces.Where(f => f.FileId == file.Id).ExecuteDeleteAsync(cancellationToken);
            file.FacesScannedAt = DateTimeOffset.UtcNow;
            var faces = found
                .Where(f => f.Embedding.Length == 512)
                .Select(f => new Face
                {
                    FileId = file.Id,
                    X = Math.Clamp(f.X, 0, 1),
                    Y = Math.Clamp(f.Y, 0, 1),
                    Width = Math.Clamp(f.Width, 0, 1),
                    Height = Math.Clamp(f.Height, 0, 1),
                    Score = f.Score,
                    Embedding = new Vector(f.Embedding),
                })
                .ToList();
            db.Faces.AddRange(faces);
            return faces;
        }

        /// <summary>
        /// Puts each face in the person most of its close matches belong to. With none in a person but enough
        /// ungrouped matches, they become a new person together. Faces someone placed by hand are never moved.
        /// </summary>
        public async Task GroupAsync(IEnumerable<Face> faces, CancellationToken cancellationToken)
        {
            foreach (var face in faces)
            {
                var current = await db.Faces.AsTracking().FirstOrDefaultAsync(f => f.Id == face.Id, cancellationToken);
                if (current is null || current.PersonId is not null || current.AssignedByUser) continue;

                var matches = (await db.Faces
                        .Where(f => f.Id != current.Id)
                        .OrderBy(f => f.Embedding.CosineDistance(current.Embedding))
                        .Take(Neighbours)
                        .Select(f => new { f.Id, f.PersonId, f.AssignedByUser, Distance = f.Embedding.CosineDistance(current.Embedding) })
                        .ToListAsync(cancellationToken))
                    .Where(m => m.Distance < _options.MatchDistance)
                    .ToList();

                var person = matches
                    .Where(m => m.PersonId is not null)
                    .GroupBy(m => m.PersonId!.Value)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Min(m => m.Distance))
                    .Select(g => (Guid?)g.Key)
                    .FirstOrDefault();
                if (person is { } existing)
                {
                    current.PersonId = existing;
                    continue;
                }

                var ungrouped = matches.Where(m => m.PersonId is null && !m.AssignedByUser).Select(m => m.Id).ToList();
                if (ungrouped.Count + 1 < _options.MinFaces) continue;

                var created = new Person();
                db.People.Add(created);
                current.PersonId = created.Id;
                await db.SaveChangesAsync(cancellationToken);
                await db.Faces.Where(f => ungrouped.Contains(f.Id) && f.PersonId == null)
                    .ExecuteUpdateAsync(f => f.SetProperty(x => x.PersonId, created.Id), cancellationToken);
            }
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
