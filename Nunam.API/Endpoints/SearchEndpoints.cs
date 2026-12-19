using System.Security.Claims;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.API.Services;

namespace Nunam.API.Endpoints
{
    public static class SearchEndpoints
    {
        public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder app)
        {
            app.MapGet("/api/search", SearchAsync)
                .WithName("Search")
                .WithSummary("Search indexed files. An empty q lists files newest first, with the same filters.");
            app.MapPost("/api/search/picture", SearchPictureAsync)
                .WithSummary("Takes a picture as the request body and returns a token to search with as like:<token>.");
            return app;
        }

        private static async Task<IResult> SearchPictureAsync(HttpRequest http, ImageSearch images, CancellationToken cancellationToken)
        {
            if (http.ContentLength > ImageSearch.MaxPictureBytes)
            {
                return TypedResults.Problem($"Use a picture of at most {ImageSearch.MaxPictureBytes / (1024 * 1024)} MB.", statusCode: StatusCodes.Status413PayloadTooLarge);
            }
            using var body = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await http.Body.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (body.Length + read > ImageSearch.MaxPictureBytes)
                {
                    return TypedResults.Problem($"Use a picture of at most {ImageSearch.MaxPictureBytes / (1024 * 1024)} MB.", statusCode: StatusCodes.Status413PayloadTooLarge);
                }
                body.Write(buffer, 0, read);
            }

            try
            {
                return TypedResults.Ok(new PictureToken(await images.RememberPictureAsync(body.ToArray(), cancellationToken)));
            }
            catch (InvalidDataException ex)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["picture"] = [ex.Message] });
            }
            catch (ImageSearchUnavailableException ex)
            {
                return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        private static async Task<IResult> SearchAsync(
            [AsParameters] SearchRequest request, ClaimsPrincipal user, MachineScope scope, SearchService search,
            CancellationToken cancellationToken)
        {
            var parsed = SearchRequestParser.Parse(request, out var errors);
            if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

            try
            {
                var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
                return TypedResults.Ok(await search.SearchAsync(parsed, machineIds, cancellationToken));
            }
            catch (SearchSyntaxException ex)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["q"] = [ex.Message] });
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.InvalidRegularExpression)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["The ~ pattern isn't a valid regular expression: " + ex.MessageText] });
            }
            catch (SemanticSearchUnavailableException ex)
            {
                return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.QueryCanceled && !cancellationToken.IsCancellationRequested)
            {
                return TypedResults.Problem("The search took too long. Try fewer or more specific words.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }
    }
}
