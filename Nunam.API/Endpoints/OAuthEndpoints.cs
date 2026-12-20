using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Nunam.API.Auth;
using Nunam.Core.Data;
using Nunam.Core.Entities;

namespace Nunam.API.Endpoints
{
    /// <summary>
    /// OAuth 2.1 for the MCP server, as the MCP authorization spec asks: discovery documents, dynamic client
    /// registration, the authorization code flow with PKCE (S256 only) for public clients, rotating refresh
    /// tokens and revocation. The user signs in and consents in the web UI (<c>/oauth/authorize</c>), which
    /// calls <c>/api/oauth/authorize</c> with its session. Tokens are good for <c>/api/mcp</c> only.
    /// </summary>
    public static class OAuthEndpoints
    {
        public const string Scope = "mcp";
        public const string McpPath = "/api/mcp";
        public const string AccessTokenPrefix = "nunam_oat_";
        private const string RefreshTokenPrefix = "nunam_ort_";
        private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan AccessLifetime = TimeSpan.FromHours(1);
        private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(30);
        private const int MaxRedirectUris = 10;
        private static readonly TimeSpan UnusedClientLifetime = TimeSpan.FromDays(1);

        public static IEndpointRouteBuilder MapOAuthEndpoints(this IEndpointRouteBuilder app)
        {
            app.MapGet("/.well-known/oauth-protected-resource", ResourceMetadata).AllowAnonymous().ExcludeFromDescription();
            app.MapGet("/.well-known/oauth-protected-resource" + McpPath, ResourceMetadata).AllowAnonymous().ExcludeFromDescription();
            app.MapGet("/.well-known/oauth-authorization-server", ServerMetadata).AllowAnonymous().ExcludeFromDescription();

            var oauth = app.MapGroup("/api/oauth");
            oauth.MapPost("/register", RegisterAsync).AllowAnonymous().RequireRateLimiting(Policies.PasswordAttempts);
            oauth.MapPost("/token", TokenAsync).AllowAnonymous().RequireRateLimiting(Policies.PasswordAttempts);
            oauth.MapPost("/revoke", RevokeAsync).AllowAnonymous();
            oauth.MapGet("/authorize", DescribeAsync);
            oauth.MapPost("/authorize", AuthorizeAsync);

            var apps = app.MapGroup("/api/account/apps");
            apps.MapGet("/", ListAppsAsync);
            apps.MapDelete("/{id:guid}", DisconnectAsync);
            return app;
        }

        /// <summary>The address people reach Nunam at: <c>Auth:PublicUrl</c>, or the request's own.</summary>
        public static string Origin(HttpRequest request, AuthOptions options) =>
            string.IsNullOrWhiteSpace(options.PublicUrl) ? $"{request.Scheme}://{request.Host}" : options.PublicUrl.TrimEnd('/');

        public static string ResourceMetadataUrl(HttpRequest request, AuthOptions options) =>
            Origin(request, options) + "/.well-known/oauth-protected-resource" + McpPath;

        private static IResult ResourceMetadata(HttpRequest request, IOptions<AuthOptions> options)
        {
            var origin = Origin(request, options.Value);
            return TypedResults.Json(new Dictionary<string, object>
            {
                ["resource"] = origin + McpPath,
                ["authorization_servers"] = new[] { origin },
                ["scopes_supported"] = new[] { Scope },
                ["bearer_methods_supported"] = new[] { "header" },
                ["resource_name"] = "Nunam",
            });
        }

        private static IResult ServerMetadata(HttpRequest request, IOptions<AuthOptions> options)
        {
            var origin = Origin(request, options.Value);
            return TypedResults.Json(new Dictionary<string, object>
            {
                ["issuer"] = origin,
                ["authorization_endpoint"] = origin + "/oauth/authorize",
                ["token_endpoint"] = origin + "/api/oauth/token",
                ["registration_endpoint"] = origin + "/api/oauth/register",
                ["revocation_endpoint"] = origin + "/api/oauth/revoke",
                ["scopes_supported"] = new[] { Scope },
                ["response_types_supported"] = new[] { "code" },
                ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
                ["code_challenge_methods_supported"] = new[] { "S256" },
                ["token_endpoint_auth_methods_supported"] = new[] { "none" },
                ["revocation_endpoint_auth_methods_supported"] = new[] { "none" },
            });
        }

        public record RegistrationRequest(
            [property: JsonPropertyName("redirect_uris")] string[]? RedirectUris,
            [property: JsonPropertyName("client_name")] string? ClientName);

        /// <summary>
        /// Registers a public client (no secret: PKCE protects the code). Whatever authentication method
        /// is asked for, the answer is <c>none</c>, which RFC 7591 lets a server decide.
        /// </summary>
        private static async Task<IResult> RegisterAsync(RegistrationRequest request, NunamDbContext db, ILogger<OAuthClient> logger, CancellationToken cancellationToken)
        {
            var uris = (request.RedirectUris ?? []).Select(u => u?.Trim() ?? "").Distinct().ToArray();
            if (uris.Length is 0 or > MaxRedirectUris || uris.Any(u => !IsAllowedRedirect(u)))
            {
                return Error("invalid_redirect_uri", $"Give 1 to {MaxRedirectUris} redirect URIs: https, http on this computer (localhost), or an app's own scheme.", 400);
            }
            var name = request.ClientName?.Trim() is { Length: > 0 } n ? (n.Length <= 100 ? n : n[..100]) : "Unnamed app";

            // Registration is open; clients that never got a user's consent don't pile up.
            var stale = DateTimeOffset.UtcNow - UnusedClientLifetime;
            await db.OAuthClients.Where(c => c.Created < stale && !c.Grants.Any()).ExecuteDeleteAsync(cancellationToken);

            var client = new OAuthClient { ClientId = "nunam_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(18)), Name = name, RedirectUris = uris };
            db.OAuthClients.Add(client);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Registered OAuth client {Name} ({ClientId}) for {Redirects}", name, client.ClientId, string.Join(", ", uris));
            return TypedResults.Json(new Dictionary<string, object>
            {
                ["client_id"] = client.ClientId,
                ["client_id_issued_at"] = client.Created.ToUnixTimeSeconds(),
                ["client_name"] = name,
                ["redirect_uris"] = uris,
                ["grant_types"] = new[] { "authorization_code", "refresh_token" },
                ["response_types"] = new[] { "code" },
                ["token_endpoint_auth_method"] = "none",
                ["scope"] = Scope,
            }, statusCode: StatusCodes.Status201Created);
        }

        public record AuthorizeQuery(
            string? ResponseType, string? ClientId, string? RedirectUri, string? CodeChallenge, string? CodeChallengeMethod,
            string? State, string? Scope, string? Resource);

        /// <param name="RedirectHost">Where the app sends the user back: the one part of the request it can't fake.</param>
        public record AuthorizeInfo(string ClientName, string RedirectUri, string RedirectHost, bool CanReadFiles);

        public record AuthorizeDecision(AuthorizeQuery Request, bool Approve);

        public record AuthorizeRedirect(string RedirectTo);

        private record PendingCode(Guid UserId, Guid ClientId, string RedirectUri, string CodeChallenge, string Scope);

        private static async Task<Results<Ok<AuthorizeInfo>, ValidationProblem>> DescribeAsync(
            [AsParameters] AuthorizeQueryParameters query, HttpRequest http, NunamDbContext db, IOptions<AuthOptions> options, CancellationToken cancellationToken)
        {
            var (client, redirect, error) = await ValidateAsync(query.ToQuery(), http, db, options.Value, cancellationToken);
            if (error is not null) return Invalid(error);
            var readFiles = await db.AssistantSettings.AnyAsync(s => s.McpReadsFiles, cancellationToken);
            return TypedResults.Ok(new AuthorizeInfo(client!.Name, redirect!, RedirectHost(redirect!), readFiles));
        }

        /// <summary>Query-string binding for <see cref="AuthorizeQuery"/>, under OAuth's snake_case names.</summary>
        public record AuthorizeQueryParameters(
            [FromQuery(Name = "response_type")] string? ResponseType,
            [FromQuery(Name = "client_id")] string? ClientId,
            [FromQuery(Name = "redirect_uri")] string? RedirectUri,
            [FromQuery(Name = "code_challenge")] string? CodeChallenge,
            [FromQuery(Name = "code_challenge_method")] string? CodeChallengeMethod,
            [FromQuery(Name = "state")] string? State,
            [FromQuery(Name = "scope")] string? Scope,
            [FromQuery(Name = "resource")] string? Resource)
        {
            public AuthorizeQuery ToQuery() => new(ResponseType, ClientId, RedirectUri, CodeChallenge, CodeChallengeMethod, State, Scope, Resource);
        }

        private static async Task<Results<Ok<AuthorizeRedirect>, ValidationProblem>> AuthorizeAsync(
            AuthorizeDecision decision, ClaimsPrincipal user, HttpRequest http, NunamDbContext db, IMemoryCache cache,
            IOptions<AuthOptions> options, ILogger<OAuthGrant> logger, CancellationToken cancellationToken)
        {
            var query = decision.Request;
            var (client, redirect, error) = await ValidateAsync(query, http, db, options.Value, cancellationToken);
            if (error is not null) return Invalid(error);

            var back = new Dictionary<string, string?>();
            if (decision.Approve)
            {
                var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                cache.Set(CodeKey(code), new PendingCode(user.UserId(), client!.Id, redirect!, query.CodeChallenge!, Scope),
                    new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = CodeLifetime, Size = 1 });
                back["code"] = code;
                logger.LogInformation("{User} allowed OAuth client {Name} ({ClientId})", user.Identity!.Name, client.Name, client.ClientId);
            }
            else
            {
                back["error"] = "access_denied";
            }
            if (query.State is not null) back["state"] = query.State;
            back["iss"] = Origin(http, options.Value);
            return TypedResults.Ok(new AuthorizeRedirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(redirect!, back)));
        }

        /// <summary>
        /// Checks an authorization request before anything is shown or sent: an unknown client or redirect URI
        /// is never redirected to, since that would hand codes, or at least the user, to whoever asked.
        /// </summary>
        private static async Task<(OAuthClient? Client, string? Redirect, string? Error)> ValidateAsync(
            AuthorizeQuery query, HttpRequest http, NunamDbContext db, AuthOptions options, CancellationToken cancellationToken)
        {
            var client = query.ClientId is null ? null : await db.OAuthClients.FirstOrDefaultAsync(c => c.ClientId == query.ClientId, cancellationToken);
            if (client is null) return (null, null, "This app isn't registered with Nunam. Connect it again from the app.");
            var redirect = query.RedirectUri ?? (client.RedirectUris.Length == 1 ? client.RedirectUris[0] : null);
            if (redirect is null || !client.RedirectUris.Any(r => RedirectMatches(r, redirect)))
            {
                return (null, null, "The app asked to return to an address it didn't register.");
            }
            if (query.ResponseType != "code") return (null, null, "The app asked for a kind of sign-in Nunam doesn't offer (response_type must be code).");
            if (string.IsNullOrEmpty(query.CodeChallenge) || query.CodeChallengeMethod != "S256")
            {
                return (null, null, "The app didn't use PKCE with S256, which Nunam requires.");
            }
            if (query.Resource is { } resource && !IsThisResource(resource, Origin(http, options)))
            {
                return (null, null, "The app asked for access to a different server.");
            }
            return (client, redirect, null);
        }

        private static async Task<IResult> TokenAsync(HttpRequest http, NunamDbContext db, IMemoryCache cache, IOptions<AuthOptions> options, CancellationToken cancellationToken)
        {
            if (!http.HasFormContentType) return Error("invalid_request", "Send the request as application/x-www-form-urlencoded.");
            var form = await http.ReadFormAsync(cancellationToken);
            string? Field(string name) => form.TryGetValue(name, out var v) ? v.ToString() : null;
            var clientId = Field("client_id") ?? BasicClientId(http);
            var client = clientId is null ? null : await db.OAuthClients.FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
            if (client is null) return Error("invalid_client", "Unknown client.", 401);
            if (Field("resource") is { } resource && !IsThisResource(resource, Origin(http, options.Value)))
            {
                return Error("invalid_target", "Tokens are only for this server's MCP endpoint.");
            }

            var now = DateTimeOffset.UtcNow;
            switch (Field("grant_type"))
            {
                case "authorization_code":
                {
                    var code = Field("code") ?? "";
                    if (!cache.TryGetValue(CodeKey(code), out PendingCode? pending) || pending is null) return Error("invalid_grant", "The code is unknown, used or expired.");
                    cache.Remove(CodeKey(code));
                    if (pending.ClientId != client.Id || Field("redirect_uri") is { } uri && uri != pending.RedirectUri)
                    {
                        return Error("invalid_grant", "The code was issued to another client or redirect URI.");
                    }
                    var verifier = Field("code_verifier") ?? "";
                    var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                    if (verifier.Length is < 43 or > 128 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(pending.CodeChallenge)))
                    {
                        return Error("invalid_grant", "The code verifier doesn't match.");
                    }
                    if (!await db.Users.AnyAsync(u => u.Id == pending.UserId && !u.Disabled, cancellationToken)) return Error("invalid_grant", "The account is disabled.");

                    var grant = new OAuthGrant { UserId = pending.UserId, ClientId = client.Id, Scope = pending.Scope };
                    var tokens = Issue(grant, now);
                    db.OAuthGrants.Add(grant);
                    await db.SaveChangesAsync(cancellationToken);
                    return tokens;
                }
                case "refresh_token":
                {
                    var hash = SessionTokens.Hash(Field("refresh_token") ?? "");
                    var grant = await db.OAuthGrants.AsTracking()
                        .FirstOrDefaultAsync(g => g.RefreshTokenHash == hash && g.ClientId == client.Id && !g.User.Disabled, cancellationToken);
                    if (grant is null || grant.RefreshExpiresAt <= now) return Error("invalid_grant", "The refresh token is unknown, replaced or expired.");
                    var tokens = Issue(grant, now);
                    await db.SaveChangesAsync(cancellationToken);
                    return tokens;
                }
                default:
                    return Error("unsupported_grant_type", "Use authorization_code or refresh_token.");
            }
        }

        /// <summary>New access and refresh tokens for <paramref name="grant"/>; the ones before stop working.</summary>
        private static IResult Issue(OAuthGrant grant, DateTimeOffset now)
        {
            var access = AccessTokenPrefix + SessionTokens.Create();
            var refresh = RefreshTokenPrefix + SessionTokens.Create();
            grant.AccessTokenHash = SessionTokens.Hash(access);
            grant.AccessExpiresAt = now + AccessLifetime;
            grant.RefreshTokenHash = SessionTokens.Hash(refresh);
            grant.RefreshExpiresAt = now + RefreshLifetime;
            grant.LastUsedAt = now;
            return NoStore(TypedResults.Json(new Dictionary<string, object>
            {
                ["access_token"] = access,
                ["token_type"] = "Bearer",
                ["expires_in"] = (int)AccessLifetime.TotalSeconds,
                ["refresh_token"] = refresh,
                ["scope"] = grant.Scope,
            }));
        }

        /// <summary>RFC 7009: either token ends the whole grant. Unknown tokens succeed too, as the RFC asks.</summary>
        private static async Task<IResult> RevokeAsync(HttpRequest http, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (!http.HasFormContentType) return Error("invalid_request", "Send the request as application/x-www-form-urlencoded.");
            var form = await http.ReadFormAsync(cancellationToken);
            var hash = SessionTokens.Hash(form["token"].ToString());
            await db.OAuthGrants.Where(g => g.AccessTokenHash == hash || g.RefreshTokenHash == hash).ExecuteDeleteAsync(cancellationToken);
            return TypedResults.Ok();
        }

        public record ConnectedApp(Guid Id, string Name, string RedirectHost, DateTimeOffset ConnectedAt, DateTimeOffset? LastUsedAt);

        private static async Task<List<ConnectedApp>> ListAppsAsync(ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            var now = DateTimeOffset.UtcNow;
            var rows = await db.OAuthGrants.Where(g => g.UserId == userId && g.RefreshExpiresAt > now)
                .OrderByDescending(g => g.Created)
                .Select(g => new { g.Id, g.Client.Name, g.Client.RedirectUris, g.Created, g.LastUsedAt })
                .ToListAsync(cancellationToken);
            return [.. rows.Select(r => new ConnectedApp(r.Id, r.Name, r.RedirectUris.Length > 0 ? RedirectHost(r.RedirectUris[0]) : "", r.Created, r.LastUsedAt))];
        }

        private static async Task<Results<NoContent, NotFound>> DisconnectAsync(Guid id, ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            var deleted = await db.OAuthGrants.Where(g => g.Id == id && g.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
        }

        /// <summary>https anywhere, plain http only back to this computer, or an app's own scheme; never a script or data URL.</summary>
        private static bool IsAllowedRedirect(string uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !string.IsNullOrEmpty(parsed.Fragment)) return false;
            return parsed.Scheme switch
            {
                "https" => true,
                "http" => parsed.IsLoopback,
                "javascript" or "data" or "file" or "vbscript" or "blob" or "about" or "ftp" => false,
                _ => true,
            };
        }

        /// <summary>Exact, except that a loopback redirect may use any port (RFC 8252 §7.3): desktop apps listen on a free one.</summary>
        private static bool RedirectMatches(string registered, string requested)
        {
            if (registered == requested) return true;
            return Uri.TryCreate(registered, UriKind.Absolute, out var a) && Uri.TryCreate(requested, UriKind.Absolute, out var b)
                && a.Scheme == "http" && b.Scheme == "http" && a.IsLoopback && b.IsLoopback
                && a.Host == b.Host && a.PathAndQuery == b.PathAndQuery;
        }

        private static bool IsThisResource(string resource, string origin)
        {
            var r = resource.TrimEnd('/');
            return r == origin + McpPath || r == origin;
        }

        private static string RedirectHost(string uri) =>
            Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ? (parsed.IsLoopback ? "this computer (" + parsed.Authority + ")" : parsed.Scheme is "https" or "http" ? parsed.Host : parsed.Scheme + ":") : uri;

        private static string? BasicClientId(HttpRequest http)
        {
            var header = http.Headers.Authorization.ToString();
            if (!header.StartsWith("Basic ", StringComparison.Ordinal)) return null;
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..].Trim()));
                return Uri.UnescapeDataString(decoded.Split(':', 2)[0]);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static string CodeKey(string code) => "oauth-code:" + Convert.ToHexString(SessionTokens.Hash(code));

        private static IResult Error(string error, string description, int status = 400) =>
            NoStore(TypedResults.Json(new Dictionary<string, string> { ["error"] = error, ["error_description"] = description }, statusCode: status));

        private static IResult NoStore(IResult result) => new NoStoreResult(result);

        private static ValidationProblem Invalid(string message) =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["request"] = [message] });

        private sealed class NoStoreResult(IResult inner) : IResult
        {
            public Task ExecuteAsync(HttpContext http)
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.Pragma = "no-cache";
                return inner.ExecuteAsync(http);
            }
        }
    }
}
