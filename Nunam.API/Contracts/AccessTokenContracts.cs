namespace Nunam.API.Contracts
{
    /// <param name="Prefix">The token's first characters, to tell tokens apart.</param>
    public record AccessTokenInfo(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

    public record CreateAccessTokenRequest(string Name);

    /// <param name="Token">Shown once; only its hash is stored.</param>
    public record CreatedAccessToken(AccessTokenInfo Info, string Token);
}
