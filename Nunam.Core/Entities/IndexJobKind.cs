namespace Nunam.Core.Entities
{
    public enum IndexJobKind
    {
        Parse = 0,
        Describe = 1,
        Embed = 2,

        /// <summary>Rates an image's preview with the safety check, so describe providers limited by rating can take it.</summary>
        Classify = 3,

        /// <summary>Finds the faces in an image's preview and groups them into people.</summary>
        Faces = 4,

        /// <summary>Turns an image's preview into a vector for searching with a picture or with words.</summary>
        ImageEmbed = 5,
    }
}
