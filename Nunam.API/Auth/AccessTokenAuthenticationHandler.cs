using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nunam.Core.Data;

namespace Nunam.API.Auth
{
    /// <summary>
    /// Signs an MCP client in as its user from a personal access token sent as <c>Authorization: Bearer</c>.
    /// Only the MCP endpoint accepts this scheme, and it never reads cookies, so a browser can't be steered into it.
    /// </summary>
    public class AccessTokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory loggerFactory,
        UrlEncoder encoder,
        NunamDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
    {
        public const string SchemeName = "NunamAccessToken";
        public const string TokenPrefix = "nunam_pat_";

        private static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(1);

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return AuthenticateResult.NoResult();
            var token = header["Bearer ".Length..].Trim();
            if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || token.Length > 128) return AuthenticateResult.Fail("Malformed token.");

            var hash = SessionTokens.Hash(token);
            var found = await db.AccessTokens
                .Where(t => t.TokenHash == hash && !t.User.Disabled)
                .Select(t => new { t.Id, t.LastUsedAt, t.UserId, t.User.UserName, t.User.DisplayName, t.User.Role })
                .FirstOrDefaultAsync(Context.RequestAborted);
            if (found is null) return AuthenticateResult.Fail("Unknown access token.");

            var now = DateTimeOffset.UtcNow;
            if (found.LastUsedAt is null || now - found.LastUsedAt > LastUsedResolution)
            {
                await db.AccessTokens.Where(t => t.Id == found.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.LastUsedAt, now), Context.RequestAborted);
            }

            var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, found.UserId.ToString()),
                    new Claim(ClaimTypes.Name, found.UserName),
                    new Claim(CurrentUser.DisplayNameClaim, found.DisplayName),
                    new Claim(ClaimTypes.Role, found.Role.ToString()),
                ],
                SchemeName);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = "Bearer";
            return Task.CompletedTask;
        }
    }
}
