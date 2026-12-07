namespace Nunam.Core.Entities
{
    /// <summary>A group of faces taken to be one person. Shared by every user; each sees only the faces on machines they can search.</summary>
    public class Person : EntityBase
    {
        /// <summary><c>null</c> until someone names the group.</summary>
        public string? Name { get; set; }

        /// <summary>Left off the People page, for strangers in the background of photos.</summary>
        public bool Hidden { get; set; }

        public List<Face> Faces { get; set; } = [];
    }
}
