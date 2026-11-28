namespace Nunam.Core.Entities
{
    /// <summary>How private an image is, ordered from least to most: describe providers can be limited to the lower ones.</summary>
    public enum ImageSafety
    {
        /// <summary>No nudity, and no person with much skin showing: documents, places, objects, clothed people.</summary>
        Safe,

        /// <summary>A person in swimwear or underwear, shirtless, bathing or partly dressed, or a child not fully dressed.</summary>
        Sensitive,

        /// <summary>Nudity or sexual content.</summary>
        Explicit,
    }

    /// <summary>Which check rated an image.</summary>
    public enum SafetySource
    {
        /// <summary>The built-in nudity classifier. It doesn't look for people, so it can't tell a beach photo from a beach.</summary>
        Local,

        /// <summary>A vision model asked about nudity, people and children.</summary>
        Vision,
    }

    public enum SafetyCheckMode
    {
        Off,
        Local,

        /// <summary>The vision model, with the local classifier when the model can't be reached.</summary>
        Vision,
    }
}
