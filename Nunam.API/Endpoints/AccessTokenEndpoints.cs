using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.Core.Data;
using Nunam.Core.Entities;

namespace Nunam.API.Endpoints
{
    /// <summary>Each user's personal access tokens, which MCP clients sign in with.</summary>
    public static class AccessTokenEndpoints
    {
        private const int MaxTokens = 20;

        public static IEndpointRouteBuilder MapAccessTokenEndpoints(this IEndpointRouteBuilder app)
        {
            var tokens = app.MapGroup("/api/account/tokens");
            tokens.MapGet("/", ListAsync);
            tokens.MapPost("/", CreateAsync);
            tokens.MapDelete("/{id:guid}", DeleteAsync);
            return app;
        }

        private static async Task<List<AccessTokenInfo>> ListAsync(ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            return await db.AccessTokens.Where(t => t.UserId == userId)
                .OrderByDescending(t => t.Created)
                .Select(t => new AccessTokenInfo(t.Id, t.Name, t.Prefix, t.Created, t.LastUsedAt))
                .ToListAsync(cancellationToken);
        }

        private static async Task<Results<Ok<CreatedAccessToken>, ValidationProblem>> CreateAsync(
            CreateAccessTokenRequest request, ClaimsPrincipal user, NunamDbContext db, ILogger<AccessToken> logger, CancellationToken cancellationToken)
        {
            var name = request.Name?.Trim() ?? "";
            if (name.Length is 0 or > 100) return Problem("name", "Name the token, in at most 100 characters.");
            var userId = user.UserId();
            if (await db.AccessTokens.CountAsync(t => t.UserId == userId, cancellationToken) >= MaxTokens)
            {
                return Problem("name", $"You have {MaxTokens} tokens already. Delete one you no longer use.");
            }

            var token = AccessTokenAuthenticationHandler.TokenPrefix + SessionTokens.Create();
            var row = new AccessToken { UserId = userId, Name = name, TokenHash = SessionTokens.Hash(token), Prefix = token[..(AccessTokenAuthenticationHandler.TokenPrefix.Length + 4)] };
            db.AccessTokens.Add(row);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("{User} created access token {Name}", user.Identity!.Name, name);
            return TypedResults.Ok(new CreatedAccessToken(new AccessTokenInfo(row.Id, row.Name, row.Prefix, row.Created, null), token));
        }

        private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            var deleted = await db.AccessTokens.Where(t => t.Id == id && t.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
        }

        private static ValidationProblem Problem(string field, string message) =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
    }
}
