using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Nunam.API.Contracts;
using Nunam.Core.AI;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using System.Text.RegularExpressions;
using Pgvector;

namespace Nunam.API.Services
{
    /// <summary>
    /// Keyword, semantic and hybrid search over <c>files</c>. Hybrid merges the keyword and semantic
    /// rankings with reciprocal rank fusion: <c>ts_rank</c> and cosine similarity live on unrelated
    /// scales, so adding them would let one side drown out the other, while ranks combine cleanly. A third
    /// ranking compares images' SigLIP vectors with the picture searched with (<c>like:</c>) or, failing
    /// that, with the words.
    /// </summary>
    public partial class SearchService(
        NunamDbContext db,
        IAIInferenceService ai,
        IOptions<SearchOptions> options,
        IOptions<FaceOptions> faceOptions,
        ImageSearch imageSearch,
        ILogger<SearchService> logger)
    {
        /// <summary>The usual RRF constant; it damps how much the very top ranks dominate.</summary>
        private const int RrfK = 60;

        private const int SnippetSourceChars = 100_000;
        private const string MatchStart = "\uE000";
        private const string MatchEnd = "\uE001";
        private readonly SearchOptions _options = options.Value;

        /// <param name="machineIds">Machines whose files may be returned; <c>null</c> for all.</param>
        public async Task<SearchResponse> SearchAsync(ParsedSearch search, Guid[]? machineIds, CancellationToken cancellationToken)
        {
            var (request, mode, type, _, _, parsedQuery) = search;
            var query = parsedQuery.Text.Trim();
            var limit = Math.Clamp(request.Limit ?? 20, 1, _options.MaxLimit);
            var offset = Math.Max(request.Offset ?? 0, 0);

            Vector? embedding = null;
            string? warning = null;
            if (query.Length > 0 && mode != SearchMode.Keyword)
            {
                (embedding, warning) = await TryEmbedAsync(query, cancellationToken);
                if (embedding is null && mode == SearchMode.Semantic)
                {
                    throw new SemanticSearchUnavailableException(
                        "The AI backend is unreachable, and semantic search needs it to read the query.");
                }
            }

            var useKeyword = query.Length > 0 && mode != SearchMode.Semantic;
            var useSemantic = embedding is not null;

            float[]? picture = null;
            var byPicture = parsedQuery.Picture is not null;
            if (parsedQuery.Picture is { } like)
            {
                picture = await PictureAsync(like, machineIds, cancellationToken);
            }
            else if (query.Length > 0 && mode != SearchMode.Keyword)
            {
                picture = await imageSearch.TryEmbedTextAsync(query, cancellationToken);
            }
            var useVisual = picture is not null;

            var parameters = FilterParameters(request, type, machineIds, search.Safety, search.Unrated);
            parameters.AddRange(
            [
                new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = query },
                new NpgsqlParameter("match_any", NpgsqlDbType.Boolean) { Value = mode == SearchMode.Hybrid },
                new NpgsqlParameter("semantic_margin", NpgsqlDbType.Double) { Value = _options.SemanticRelativeMargin },
                new NpgsqlParameter("name_pattern", NpgsqlDbType.Text) { Value = "%" + EscapeLike(query) + "%" },
                new NpgsqlParameter("use_keyword", NpgsqlDbType.Boolean) { Value = useKeyword },
                new NpgsqlParameter("use_semantic", NpgsqlDbType.Boolean) { Value = useSemantic },
                new NpgsqlParameter { ParameterName = "embedding", DataTypeName = "vector", Value = (object?)embedding ?? DBNull.Value },
                new NpgsqlParameter("use_visual", NpgsqlDbType.Boolean) { Value = useVisual },
                new NpgsqlParameter { ParameterName = "picture", DataTypeName = "vector", Value = picture is null ? DBNull.Value : new Vector(picture) },
                new NpgsqlParameter("visual_min", NpgsqlDbType.Double)
                {
                    Value = byPicture ? _options.PictureMinSimilarity : _options.WordsToPictureMinSimilarity,
                },
                new NpgsqlParameter("candidates", NpgsqlDbType.Integer) { Value = _options.CandidatesPerSide },
                new NpgsqlParameter("rrf_k", NpgsqlDbType.Integer) { Value = RrfK },
                new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit },
                new NpgsqlParameter("offset", NpgsqlDbType.Integer) { Value = offset },
                new NpgsqlParameter("snippet_chars", NpgsqlDbType.Integer) { Value = SnippetSourceChars },
            ]);

            var queryFilter = parsedQuery.ToSql(parameters, out var filterErrors, faceOptions.Value.MatchDistance);
            if (filterErrors.Count > 0) throw new SearchSyntaxException(string.Join(" ", filterErrors));
            var sql = (query.Length == 0 && !byPicture ? BrowseSql : SearchSql).Replace(QueryFilterSlot, "(" + queryFilter + ")");

            // An HNSW scan returns at most hnsw.ef_search rows (default 40), fewer still when filters
            // drop some, so it is raised to the candidate count and allowed to keep scanning. SET LOCAL
            // keeps the change inside this transaction instead of leaking into the pooled connection.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Ranking and highlighting run over whole documents; a ceiling keeps one request from holding
            // a database connection and CPU for long. SET takes no bind parameters; the value is an integer.
            await db.Database.ExecuteSqlRawAsync(FormattableString.Invariant(
                $"SET LOCAL statement_timeout = {Math.Max(1, _options.StatementTimeoutSeconds) * 1000}"), cancellationToken);
            if (useSemantic || useVisual)
            {
                // SET takes no bind parameters; the value is a clamped integer.
                var efSearch = Math.Clamp(_options.CandidatesPerSide, 40, 1000);
                var settings = FormattableString.Invariant(
                    $"SET LOCAL hnsw.ef_search = {efSearch}; SET LOCAL hnsw.iterative_scan = relaxed_order");
                await db.Database.ExecuteSqlRawAsync(settings, cancellationToken);
            }

            var rows = await db.Database
                .SqlQueryRaw<SearchRow>(sql, [.. parameters])
                .ToListAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var results = rows.Select(r => new SearchResult(
                r.Id, r.FileName, r.Path, r.Machine, Enum.Parse<FileType>(r.FileType), r.Extension, r.SizeBytes,
                r.FileModifiedAt, r.Snippet is null ? null : Whitespace().Replace(r.Snippet, " ").Trim(), r.Description, r.DescriptionModel, r.HasPreview,
                r.Score is null ? null : Math.Round(r.Score.Value, 4),
                r.Similarity is null ? null : Math.Round(r.Similarity.Value, 4),
                r.Safety is null ? null : Enum.Parse<ImageSafety>(r.Safety))).ToList();

            return new SearchResponse((int)(rows.FirstOrDefault()?.Total ?? 0), mode, useSemantic, warning, results,
                query, parsedQuery.Filters);
        }

        /// <summary>The vector for <c>like:</c>: a visible file's, or an uploaded picture's.</summary>
        private async Task<float[]> PictureAsync(string like, Guid[]? machineIds, CancellationToken cancellationToken)
        {
            if (Guid.TryParse(like, out var fileId))
            {
                var file = await db.Files
                    .Where(f => f.Id == fileId && (machineIds == null || machineIds.Contains(f.MachineId)))
                    .Select(f => new { f.ImageEmbedding })
                    .FirstOrDefaultAsync(cancellationToken);
                if (file is null) throw new SearchSyntaxException($"like:{like}: there is no such file.");
                return file.ImageEmbedding?.ToArray()
                    ?? throw new SearchSyntaxException("That file hasn't been prepared for image search yet.");
            }
            return imageSearch.Recall(like)
                ?? throw new SearchSyntaxException("The picture searched with has expired. Search with it again.");
        }

        private async Task<(Vector? Embedding, string? Warning)> TryEmbedAsync(string query, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.QueryEmbeddingTimeoutSeconds));

            try
            {
                return (await ai.EmbedQueryAsync(query, timeout.Token), null);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not embed the search query; semantic ranking skipped");
                return (null, "The AI backend is unreachable, so results are keyword matches only.");
            }
        }

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        private static List<NpgsqlParameter> FilterParameters(SearchRequest request, FileType? type, Guid[]? machineIds,
            ImageSafety[]? safety, bool unrated)
        {
            var extensions = request.Ext?
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(e => (e.StartsWith('.') ? e : "." + e).ToLowerInvariant())
                .ToArray();

            return
            [
                new NpgsqlParameter("file_type", NpgsqlDbType.Text) { Value = (object?)type?.ToString() ?? DBNull.Value },
                new NpgsqlParameter("machine", NpgsqlDbType.Text) { Value = (object?)request.Machine ?? DBNull.Value },
                new NpgsqlParameter("machine_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = (object?)machineIds ?? DBNull.Value },
                new NpgsqlParameter("extensions", NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = extensions is { Length: > 0 } ? extensions : DBNull.Value,
                },
                new NpgsqlParameter("from", NpgsqlDbType.TimestampTz)
                {
                    Value = request.From is { } from ? ToUtc(from) : DBNull.Value,
                },
                // "to" is a whole day, so the bound is the start of the next one.
                new NpgsqlParameter("to", NpgsqlDbType.TimestampTz)
                {
                    Value = request.To is { } to ? ToUtc(to.AddDays(1)) : DBNull.Value,
                },
                new NpgsqlParameter("described", NpgsqlDbType.Boolean) { Value = (object?)request.Described ?? DBNull.Value },
                new NpgsqlParameter("safety", NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = safety is null ? DBNull.Value : safety.Select(s => s.ToString()).ToArray(),
                },
                new NpgsqlParameter("unrated", NpgsqlDbType.Boolean) { Value = unrated },
                // On unless asked otherwise: a client that doesn't know about it never shows explicit images.
                new NpgsqlParameter("safe_search", NpgsqlDbType.Boolean) { Value = request.SafeSearch ?? true },
            ];
        }

        private static DateTime ToUtc(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        private static string EscapeLike(string value) =>
            value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");

        // Plain conditions on files f rather than a semi-join against a filtered set: behind a semi-join
        // the planner can't use the HNSW index, and measures the distance to every embedded file.
        private const string FileFilter = """
            (@file_type IS NULL OR f.file_type = @file_type)
                  AND (@machine_ids IS NULL OR f.machine_id = ANY(@machine_ids))
                  AND (@machine IS NULL OR f.machine_id IN (SELECT id FROM machines WHERE lower(name) = lower(@machine)))
                  AND (@extensions IS NULL OR lower(f.extension) = ANY(@extensions))
                  AND (@from IS NULL OR f.file_modified_at >= @from)
                  AND (@to IS NULL OR f.file_modified_at < @to)
                  AND (@described IS NULL OR (f.description IS NOT NULL) = @described)
                  AND (@safety IS NULL OR f.safety = ANY(@safety)
                      OR (@unrated AND f.safety IS NULL AND f.preview_image IS NOT NULL))
                  AND (NOT @safe_search OR f.safety IS DISTINCT FROM 'Explicit')
                  AND /* query filter */ TRUE
            """;

        /// <summary>Where the filters typed in the search box go; filled per request, as their number varies.</summary>
        private const string QueryFilterSlot = "/* query filter */ TRUE";

        private const string ResultColumns = """
                f.id, f.file_name, f.path, m.name AS machine, f.file_type, f.extension, f.size_bytes,
                f.file_modified_at, f.description, f.description_model, f.preview_image IS NOT NULL AS has_preview, f.safety,
                p.score, p.similarity, p.total
            """;

        // Keyword mode keeps web-search syntax (all words, "phrases", -exclusions). Hybrid queries are
        // usually sentences, where requiring every word misses most relevant files, so there any word
        // matches and ts_rank_cd puts files matching more of them first.
        //
        // A filename hit ranks above body-only hits: the parser keeps "deed.txt" as one token, so
        // full-text search alone would miss a query for "deed". The two kinds of match are looked up
        // separately, so each can use its index (GIN on fts, trigram on file_name); OR-ed together
        // they need a scan of every row.
        private static readonly string SearchSql = $"""
            WITH terms AS (
                SELECT CASE WHEN @match_any
                            THEN coalesce(nullif(replace(plainto_tsquery('english', @q)::text, ' & ', ' | '), '')::tsquery, plainto_tsquery('english', @q))
                            ELSE websearch_to_tsquery('english', @q)
                       END AS query
            ),
            matches AS (
                SELECT f.id FROM files f, terms WHERE @use_keyword AND f.fts @@ terms.query
                UNION
                SELECT f.id FROM files f WHERE @use_keyword AND f.file_name ILIKE @name_pattern
            ),
            keyword AS (
                SELECT f.id,
                       row_number() OVER (ORDER BY (f.file_name ILIKE @name_pattern) DESC, ts_rank_cd(f.fts, query) DESC) AS rank
                FROM files f
                CROSS JOIN terms
                WHERE f.id IN (SELECT id FROM matches)
                  AND {FileFilter}
                ORDER BY rank
                LIMIT @candidates
            ),
            visual AS (
                SELECT id, similarity, row_number() OVER (ORDER BY similarity DESC) AS rank
                FROM (
                    SELECT f.id, 1 - (f.image_embedding <=> @picture) AS similarity
                    FROM files f
                    WHERE @use_visual
                      AND f.image_embedding IS NOT NULL
                      AND {FileFilter}
                    ORDER BY f.image_embedding <=> @picture
                    LIMIT @candidates
                ) v
                WHERE similarity >= @visual_min
            ),
            nearest AS (
                SELECT f.id, 1 - (f.embedding <=> @embedding) AS similarity
                FROM files f
                WHERE @use_semantic
                  AND f.embedding IS NOT NULL
                  AND {FileFilter}
                ORDER BY f.embedding <=> @embedding
                LIMIT @candidates
            ),
            semantic AS (
                SELECT id, similarity, row_number() OVER (ORDER BY similarity DESC) AS rank
                FROM (SELECT id, similarity, max(similarity) OVER () AS best FROM nearest) n
                WHERE similarity >= best - @semantic_margin
            ),
            fused AS (
                SELECT id, sum(1.0 / (@rrf_k + rank)) AS score,
                       -- The two similarities are on different scales; the text one, when there is one.
                       coalesce(max(similarity) FILTER (WHERE side = 's'), max(similarity)) AS similarity
                FROM (
                    SELECT id, rank, NULL::double precision AS similarity, 'k' AS side FROM keyword
                    UNION ALL SELECT id, rank, similarity, 's' FROM semantic
                    UNION ALL SELECT id, rank, similarity, 'v' FROM visual
                ) ranked
                GROUP BY id
            ),
            page AS (
                SELECT id, score, similarity, count(*) OVER () AS total
                FROM fused
                ORDER BY score DESC, id
                LIMIT @limit OFFSET @offset
            )
            SELECT {ResultColumns},
                   CASE WHEN f.content IS NULL THEN NULL
                        ELSE ts_headline('english', left(f.content, @snippet_chars), (SELECT query FROM terms),
                             'StartSel="{MatchStart}", StopSel="{MatchEnd}", MaxWords=30, MinWords=12, MaxFragments=2, FragmentDelimiter=" … "')
                   END AS snippet
            FROM page p
            JOIN files f ON f.id = p.id
            JOIN machines m ON m.id = f.machine_id
            ORDER BY p.score DESC, f.id
            """;

        private static readonly string BrowseSql = $"""
            WITH page AS (
                SELECT f.id, NULL::double precision AS score, NULL::double precision AS similarity, count(*) OVER () AS total
                FROM files f
                WHERE {FileFilter}
                ORDER BY f.file_modified_at DESC NULLS LAST, f.id
                LIMIT @limit OFFSET @offset
            )
            SELECT {ResultColumns}, left(f.content, 200) AS snippet
            FROM page p
            JOIN files f ON f.id = p.id
            JOIN machines m ON m.id = f.machine_id
            ORDER BY f.file_modified_at DESC NULLS LAST, f.id
            """;

        private class SearchRow
        {
            public Guid Id { get; set; }
            public string FileName { get; set; } = default!;
            public string Path { get; set; } = default!;
            public string Machine { get; set; } = default!;
            public string FileType { get; set; } = default!;
            public string? Extension { get; set; }
            public long? SizeBytes { get; set; }
            public DateTimeOffset? FileModifiedAt { get; set; }
            public string? Description { get; set; }
            public string? DescriptionModel { get; set; }
            public bool HasPreview { get; set; }
            public string? Safety { get; set; }
            public double? Score { get; set; }
            public double? Similarity { get; set; }
            public long Total { get; set; }
            public string? Snippet { get; set; }
        }
    }

    public class SemanticSearchUnavailableException(string message) : Exception(message);

    /// <summary>A filter in the search box has a value it can't use.</summary>
    public class SearchSyntaxException(string message) : Exception(message);
}
