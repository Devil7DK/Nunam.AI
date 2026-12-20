using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nunam.API.Endpoints;
using Nunam.Core.Data;

namespace Nunam.API.Auth
{
    /// <summary>
    /// Signs an MCP client in as its user from a personal access token, or an OAuth access token, sent as <c>Authorization: Bearer</c>.
    /// Only the MCP endpoint accepts this scheme, and it never reads cookies, so a browser can't be steered into it.
    /// </summary>
    public class AccessTokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory loggerFactory,
        UrlEncoder encoder,
        NunamDbContext db,
        IOptions<AuthOptions> authOptions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
    {
        public const string SchemeName = "NunamAccessToken";
        public const string TokenPrefix = "nunam_pat_";

        private static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(1);

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return AuthenticateResult.NoResult();
            var token = header["Bearer ".Length..].Trim();
            if (token.Length > 128) return AuthenticateResult.Fail("Malformed token.");
            var hash = SessionTokens.Hash(token);
            var now = DateTimeOffset.UtcNow;

            if (token.StartsWith(OAuthEndpoints.AccessTokenPrefix, StringComparison.Ordinal))
            {
                var grant = await db.OAuthGrants
                    .Where(g => g.AccessTokenHash == hash && g.AccessExpiresAt > now && !g.User.Disabled)
                    .Select(g => new { g.Id, g.LastUsedAt, g.UserId, g.User.UserName, g.User.DisplayName, g.User.Role })
                    .FirstOrDefaultAsync(Context.RequestAborted);
                if (grant is null) return AuthenticateResult.Fail("Unknown or expired access token.");
                if (grant.LastUsedAt is null || now - grant.LastUsedAt > LastUsedResolution)
                {
                    await db.OAuthGrants.Where(g => g.Id == grant.Id)
                        .ExecuteUpdateAsync(u => u.SetProperty(g => g.LastUsedAt, now), Context.RequestAborted);
                }
                return Success(grant.UserId, grant.UserName, grant.DisplayName, grant.Role.ToString());
            }
            if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal)) return AuthenticateResult.Fail("Malformed token.");

            var found = await db.AccessTokens
                .Where(t => t.TokenHash == hash && !t.User.Disabled)
                .Select(t => new { t.Id, t.LastUsedAt, t.UserId, t.User.UserName, t.User.DisplayName, t.User.Role })
                .FirstOrDefaultAsync(Context.RequestAborted);
            if (found is null) return AuthenticateResult.Fail("Unknown access token.");

            if (found.LastUsedAt is null || now - found.LastUsedAt > LastUsedResolution)
            {
                await db.AccessTokens.Where(t => t.Id == found.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.LastUsedAt, now), Context.RequestAborted);
            }

            return Success(found.UserId, found.UserName, found.DisplayName, found.Role.ToString());
        }

        private static AuthenticateResult Success(Guid userId, string userName, string displayName, string role) =>
            AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    new Claim(ClaimTypes.Name, userName),
                    new Claim(CurrentUser.DisplayNameClaim, displayName),
                    new Claim(ClaimTypes.Role, role),
                ],
                SchemeName)), SchemeName));

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            // Points a client without a token at OAuth discovery (RFC 9728), as the MCP authorization spec asks.
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            var metadata = OAuthEndpoints.ResourceMetadataUrl(Request, authOptions.Value);
            Response.Headers.WWWAuthenticate = Request.Headers.Authorization.Count > 0
                ? $"Bearer error=\"invalid_token\", resource_metadata=\"{metadata}\""
                : $"Bearer resource_metadata=\"{metadata}\", scope=\"{OAuthEndpoints.Scope}\"";
            return Task.CompletedTask;
        }
    }
}
