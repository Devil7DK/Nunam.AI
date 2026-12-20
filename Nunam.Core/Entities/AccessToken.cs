namespace Nunam.Core.Entities
{
    /// <summary>
    /// A personal access token: lets an MCP client search as its user. It reaches the MCP endpoint
    /// only, never the rest of the API, and stops working when the user deletes it or is disabled.
    /// </summary>
    public class AccessToken : EntityBase
    {
        public Guid UserId { get; set; }
        public User User { get; set; } = default!;

        /// <summary>What the user called it, such as the client it was made for.</summary>
        public string Name { get; set; } = default!;

        /// <summary>SHA-256 of the token; the token itself is shown once, when it is made.</summary>
        public byte[] TokenHash { get; set; } = default!;

        /// <summary>The token's first characters, so the user can tell tokens apart.</summary>
        public string Prefix { get; set; } = default!;

        public DateTimeOffset? LastUsedAt { get; set; }
    }
}
