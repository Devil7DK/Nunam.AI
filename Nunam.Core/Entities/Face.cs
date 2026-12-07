using Pgvector;

namespace Nunam.Core.Entities
{
    /// <summary>A face found in a file's preview image.</summary>
    public class Face : EntityBase
    {
        public Guid FileId { get; set; }
        public IndexedFile File { get; set; } = default!;

        /// <summary>The face's box, as fractions of the preview's width and height, so it holds for any size the preview is shown at.</summary>
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }

        /// <summary>How sure the detector is that this is a face, 0 to 1.</summary>
        public float Score { get; set; }

        /// <summary>ArcFace's 512-number fingerprint, normalised; faces of one person sit close together.</summary>
        public Vector Embedding { get; set; } = default!;

        public Guid? PersonId { get; set; }
        public Person? Person { get; set; }

        /// <summary>Someone put this face in its person, or took it out of one; grouping never moves it again.</summary>
        public bool AssignedByUser { get; set; }
    }
}
