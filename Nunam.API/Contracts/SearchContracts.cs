using Nunam.API.Services;
using Nunam.Core.Entities;

namespace Nunam.API.Contracts
{
    public enum SearchMode
    {
        Hybrid,
        Keyword,
        Semantic,
    }

    /// <summary>Query string of <c>GET /api/search</c>.</summary>
    /// <remarks><c>Mode</c> and <c>Type</c> are strings so they bind case-insensitively; see <see cref="SearchRequestParser"/>.</remarks>
    public record SearchRequest(
        string? Q,
        string? Mode,
        string? Type,
        string? Machine,
        string? Ext,
        DateOnly? From,
        DateOnly? To,
        bool? Described,
        int? Limit,
        int? Offset,
        string? Safety = null,
        bool? SafeSearch = null);

    /// <summary>A <see cref="SearchRequest"/> with its enum fields parsed.</summary>
    /// <param name="Safety">Ratings to keep; <c>null</c> for any.</param>
    /// <param name="Unrated">With <paramref name="Safety"/>, also images not rated yet.</param>
    /// <param name="Query"><c>Q</c> split into search text and <c>key:value</c> filters.</param>
    public record ParsedSearch(SearchRequest Request, SearchMode Mode, FileType? Type, ImageSafety[]? Safety, bool Unrated, SearchQuery Query);

    public static class SearchRequestParser
    {
        /// <summary>Every word goes into the full-text query evaluated against each result, so cost grows with it.</summary>
        public const int MaxQueryChars = 500;
        public const int MaxQueryTerms = 50;

        public static ParsedSearch Parse(SearchRequest request, out Dictionary<string, string[]> errors)
        {
            errors = [];

            var query = SearchQuery.Parse(request.Q);
            if (request.Q is { Length: > MaxQueryChars })
            {
                errors["q"] = [$"Search text is limited to {MaxQueryChars} characters."];
            }
            else if (query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > MaxQueryTerms)
            {
                errors["q"] = [$"Search text is limited to {MaxQueryTerms} words."];
            }
            else if (query.Filters.Count > MaxQueryTerms)
            {
                errors["q"] = [$"Use at most {MaxQueryTerms} filters."];
            }

            if (request.To == DateOnly.MaxValue)
            {
                errors["to"] = ["'to' is out of range."];
            }
            var mode = SearchMode.Hybrid;
            FileType? type = null;

            if (!string.IsNullOrWhiteSpace(request.Mode) && !EnumNames.TryParse(request.Mode, out mode))
            {
                errors["mode"] = [$"Unknown mode '{request.Mode}'. Use {Names<SearchMode>()}."];
            }

            if (!string.IsNullOrWhiteSpace(request.Type))
            {
                if (EnumNames.TryParse<FileType>(request.Type, out var parsed)) type = parsed;
                else errors["type"] = [$"Unknown type '{request.Type}'. Use {Names<FileType>()}."];
            }

            if (request.From is { } from && request.To is { } to && from > to)
            {
                errors["from"] = ["'from' must not be after 'to'."];
            }

            ImageSafety[]? safety = null;
            var unrated = false;
            if (!string.IsNullOrWhiteSpace(request.Safety))
            {
                var ratings = new List<ImageSafety>();
                foreach (var name in request.Safety.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (name.Equals("unrated", StringComparison.OrdinalIgnoreCase)) unrated = true;
                    else if (EnumNames.TryParse<ImageSafety>(name, out var rating)) ratings.Add(rating);
                    else errors["safety"] = [$"Unknown rating '{name}'. Use {Names<ImageSafety>()} or unrated."];
                }
                safety = [.. ratings.Distinct()];
            }

            return new ParsedSearch(request, mode, type, safety, unrated, query);
        }

        private static string Names<T>() where T : struct, Enum =>
            string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant()));
    }

    /// <param name="Text">The search text left once the filters typed in the box are taken out.</param>
    public record SearchResponse(
        int Total,
        SearchMode Mode,
        bool SemanticUsed,
        string? Warning,
        IReadOnlyList<SearchResult> Results,
        string Text,
        IReadOnlyList<QueryFilter> Filters);

    /// <summary>
    /// <see cref="Snippet"/> marks matched words with U+E000 (start) and U+E001 (end), private-use
    /// characters that never occur in indexed text, so clients can highlight without parsing HTML.
    /// </summary>
    public record SearchResult(
        Guid Id,
        string FileName,
        string Path,
        string Machine,
        FileType FileType,
        string? Extension,
        long? SizeBytes,
        DateTimeOffset? ModifiedAt,
        string? Snippet,
        string? Description,
        string? DescriptionModel,
        bool HasPreview,
        double? Score,
        double? Similarity,
        ImageSafety? Safety);
}
