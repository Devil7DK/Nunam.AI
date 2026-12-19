using NpgsqlTypes;
using Pgvector;

namespace Nunam.Core.Entities
{
    public class IndexedFile : EntityBase
    {
        public Guid MachineId { get; set; }
        public Machine Machine { get; set; } = default!;

        public string Path { get; set; } = default!;
        public string FileName { get; set; } = default!;
        public string? Extension { get; set; }
        public long? SizeBytes { get; set; }
        public FileType FileType { get; set; }

        /// <summary>The audio or video format found in the file's first bytes, which can disagree with its extension.</summary>
        public string? MediaType { get; set; }

        public DateTimeOffset? FileCreatedAt { get; set; }
        public DateTimeOffset? FileModifiedAt { get; set; }
        public DateTimeOffset IndexedAt { get; set; }

        public string? Content { get; set; }
        public string? Description { get; set; }

        /// <summary>The model that wrote <see cref="Description"/>, and the provider it was reached through.</summary>
        public string? DescriptionModel { get; set; }
        public string? DescriptionProvider { get; set; }
        public DateTimeOffset? DescribedAt { get; set; }

        /// <summary>The preview's rating; <c>null</c> until a check has looked at it.</summary>
        public ImageSafety? Safety { get; set; }
        public SafetySource? SafetySource { get; set; }

        /// <summary>The local classifier's nudity probability, 0 to 1.</summary>
        public float? SafetyScore { get; set; }
        public string? Metadata { get; set; }

        public byte[]? PreviewImage { get; set; }

        /// <summary>When the preview was last searched for faces; <c>null</c> if it never was, or changed since.</summary>
        public DateTimeOffset? FacesScannedAt { get; set; }
        public List<Face> Faces { get; set; } = [];
        public Vector? Embedding { get; set; }

        /// <summary>The preview as SigLIP sees it, compared with pictures and words searched for; <c>null</c> until done, or after the preview changed.</summary>
        public Vector? ImageEmbedding { get; set; }
        public NpgsqlTsVector? Fts { get; set; }
    }
}
