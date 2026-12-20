namespace Nunam.Core.Entities
{
    /// <summary>
    /// An app registered through OAuth dynamic client registration, such as Claude Desktop's connector.
    /// Anyone may register one, so its name is unverified: the consent page shows where it sends the user back.
    /// </summary>
    public class OAuthClient : EntityBase
    {
        /// <summary>The id the app sends; random, public.</summary>
        public string ClientId { get; set; } = default!;
        public string Name { get; set; } = default!;
        public string[] RedirectUris { get; set; } = [];

        public ICollection<OAuthGrant> Grants { get; set; } = [];
    }

    /// <summary>
    /// A user's consent for an app to use the MCP server as them, with its current tokens. Refreshing
    /// replaces both tokens; disconnecting the app deletes the grant and so both.
    /// </summary>
    public class OAuthGrant : EntityBase
    {
        public Guid UserId { get; set; }
        public User User { get; set; } = default!;

        public Guid ClientId { get; set; }
        public OAuthClient Client { get; set; } = default!;

        public string Scope { get; set; } = default!;

        /// <summary>SHA-256 of the current access token.</summary>
        public byte[] AccessTokenHash { get; set; } = default!;
        public DateTimeOffset AccessExpiresAt { get; set; }

        /// <summary>SHA-256 of the current refresh token.</summary>
        public byte[] RefreshTokenHash { get; set; } = default!;
        public DateTimeOffset RefreshExpiresAt { get; set; }

        public DateTimeOffset? LastUsedAt { get; set; }
    }
}
