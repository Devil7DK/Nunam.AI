using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using Nunam.API.Contracts;
using Nunam.Core.Entities;

namespace Nunam.API.Services
{
    /// <summary>One <c>key:value</c> filter from the search box.</summary>
    /// <param name="Raw">As typed, so a client can remove it from the query.</param>
    public record QueryFilter(string Key, string Value, bool Negated, string Raw);

    /// <summary>
    /// The search box's syntax: <c>key:value</c> filters, <c>-key:value</c> to exclude, quotes around
    /// values with spaces, and the remaining words as search text. Filters with different keys must
    /// all match; the same key given twice matches either value.
    /// </summary>
    public sealed partial class SearchQuery
    {
        public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "path", "name", "rating", "safety", "type", "ext", "machine", "described", "by", "modified", "size", "person", "face", "like",
        };

        private SearchQuery(string text, List<QueryFilter> filters)
        {
            Text = text;
            Filters = filters;
        }

        /// <summary>The words left once filters are taken out, for full-text and semantic search.</summary>
        public string Text { get; }
        public IReadOnlyList<QueryFilter> Filters { get; }

        /// <summary>
        /// The picture to rank by, from <c>like:</c>: a file's id, or the token of a picture uploaded to search
        /// with. It orders results rather than filtering them, so <see cref="ToSql"/> leaves it out.
        /// </summary>
        public string? Picture => Filters.FirstOrDefault(f => f.Key == "like" && !f.Negated)?.Value;

        public static SearchQuery Parse(string? query)
        {
            var text = new List<string>();
            var filters = new List<QueryFilter>();
            foreach (var token in Tokenize(query ?? ""))
            {
                var match = FilterToken().Match(token);
                if (match.Success && Keys.Contains(match.Groups["key"].Value) && match.Groups["value"].Value.Length > 0)
                {
                    var value = match.Groups["value"].Value;
                    if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
                    if (value.Length == 0) continue;
                    var key = match.Groups["key"].Value.ToLowerInvariant();
                    filters.Add(new QueryFilter(key == "safety" ? "rating" : key, value, match.Groups["neg"].Success, token));
                }
                else
                {
                    text.Add(token);
                }
            }
            return new SearchQuery(string.Join(' ', text), filters);
        }

        /// <summary>Splits on whitespace, keeping quoted runs (<c>path:"My Pictures"</c>, <c>"exact phrase"</c>) whole.</summary>
        private static IEnumerable<string> Tokenize(string query)
        {
            var current = new StringBuilder();
            var quoted = false;
            foreach (var c in query)
            {
                if (c == '"') quoted = !quoted;
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (current.Length > 0) yield return current.ToString();
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            if (current.Length > 0) yield return current.ToString();
        }

        /// <summary>
        /// SQL that is true for a file (<c>f</c>) matching every filter, with its values added to
        /// <paramref name="parameters"/>; <c>TRUE</c> without filters.
        /// </summary>
        /// <param name="errors">Problems with filter values, by the filter as typed.</param>
        /// <param name="faceMatchDistance">How close a face must be to count for <c>face:</c>.</param>
        public string ToSql(List<NpgsqlParameter> parameters, out List<string> errors, double faceMatchDistance = 0.5)
        {
            errors = [];
            var clauses = new List<string>();
            var index = 0;
            foreach (var group in Filters.GroupBy(f => f.Key))
            {
                if (group.Key == "like")
                {
                    errors.AddRange(group.Where(f => f.Negated).Select(f => $"{f.Raw}: a picture can't be excluded."));
                    if (group.Count(f => !f.Negated) > 1) errors.Add("Search with one picture at a time.");
                    continue;
                }
                var positive = new List<string>();
                foreach (var filter in group)
                {
                    var condition = Condition(filter, $"qf{index++}", parameters, faceMatchDistance, out var error);
                    if (error is not null)
                    {
                        errors.Add($"{filter.Raw}: {error}");
                        continue;
                    }
                    // A null (no description, no rating) counts as not matching, so excluding still keeps it.
                    if (filter.Negated) clauses.Add($"NOT coalesce({condition}, false)");
                    else positive.Add(condition!);
                }
                if (positive.Count > 0) clauses.Add("(" + string.Join(" OR ", positive) + ")");
            }
            return clauses.Count == 0 ? "TRUE" : string.Join(" AND ", clauses);
        }

        private static string? Condition(QueryFilter filter, string name, List<NpgsqlParameter> parameters, double faceMatchDistance, out string? error)
        {
            error = null;
            string Add(object value, NpgsqlDbType type)
            {
                parameters.Add(new NpgsqlParameter(name + "_" + parameters.Count, type) { Value = value });
                return "@" + parameters[^1].ParameterName;
            }
            var value = filter.Value;

            switch (filter.Key)
            {
                case "path":
                    return Pattern("replace(f.path, '\\', '/')", value.Replace('\\', '/'), Add, out error);
                case "name":
                    return Pattern("f.file_name", value, Add, out error);
                case "rating":
                    if (value.Equals("unrated", StringComparison.OrdinalIgnoreCase)) return "(f.safety IS NULL AND f.preview_image IS NOT NULL)";
                    if (EnumNames.TryParse<ImageSafety>(value, out var safety)) return $"f.safety = {Add(safety.ToString(), NpgsqlDbType.Text)}";
                    error = "use safe, sensitive, explicit or unrated.";
                    return null;
                case "type":
                    if (EnumNames.TryParse<FileType>(value.TrimEnd('s'), out var type) || EnumNames.TryParse(value, out type))
                    {
                        return $"f.file_type = {Add(type.ToString(), NpgsqlDbType.Text)}";
                    }
                    error = "use document, image, audio, video or other.";
                    return null;
                case "ext":
                    var extensions = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(e => (e.StartsWith('.') ? e : "." + e).ToLowerInvariant()).ToArray();
                    return $"lower(f.extension) = ANY({Add(extensions, NpgsqlDbType.Array | NpgsqlDbType.Text)})";
                case "machine":
                    return $"f.machine_id IN (SELECT id FROM machines WHERE name ILIKE {Add(Like(value, wildcards: true, anchored: true), NpgsqlDbType.Text)})";
                case "described":
                    if (Yes(value) is not { } described)
                    {
                        error = "use yes or no.";
                        return null;
                    }
                    return described ? "f.description IS NOT NULL" : "f.description IS NULL";
                case "by":
                    var by = Add(Like(value, wildcards: false, anchored: false), NpgsqlDbType.Text);
                    return $"(f.description_model ILIKE {by} OR f.description_provider ILIKE {by})";
                case "modified":
                    return Range(value, ParseDate, v => Add(v, NpgsqlDbType.TimestampTz), "f.file_modified_at", "a date such as 2024, 2024-03 or 2024-03-01, with >, <, or a range a..b", out error);
                case "size":
                    return Range(value, ParseSize, v => Add(v, NpgsqlDbType.Bigint), "f.size_bytes", "a size such as 10mb, with >, <, or a range a..b", out error);
                case "person":
                    if (Guid.TryParse(value, out var personId))
                    {
                        return $"EXISTS (SELECT 1 FROM faces fa WHERE fa.file_id = f.id AND fa.person_id = {Add(personId, NpgsqlDbType.Uuid)})";
                    }
                    var wildcard = value.Contains('*') || value.Contains('?');
                    return "EXISTS (SELECT 1 FROM faces fa JOIN people p ON p.id = fa.person_id WHERE fa.file_id = f.id AND p.name ILIKE "
                        + Add(Like(value, wildcard, anchored: true), NpgsqlDbType.Text) + ")";
                case "face":
                    if (!Guid.TryParse(value, out var faceId))
                    {
                        error = "use the id of a face, from a file's preview.";
                        return null;
                    }
                    // Exact rather than through the vector index, which returns too few rows without its own settings.
                    return "f.id IN (SELECT fa.file_id FROM faces fa, faces q WHERE q.id = " + Add(faceId, NpgsqlDbType.Uuid)
                        + " AND fa.embedding <=> q.embedding < " + Add(faceMatchDistance, NpgsqlDbType.Double) + ")";
                default:
                    error = "unknown filter.";
                    return null;
            }
        }

        /// <summary><c>~regex</c>, a wildcard pattern matching the whole value, or text it contains.</summary>
        private static string? Pattern(string column, string value, Func<object, NpgsqlDbType, string> add, out string? error)
        {
            error = null;
            if (value.StartsWith('~'))
            {
                var regex = value[1..];
                if (regex.Length == 0)
                {
                    error = "give a regular expression after ~.";
                    return null;
                }
                return $"{column} ~* {add(regex, NpgsqlDbType.Text)}";
            }
            var wildcards = value.Contains('*') || value.Contains('?');
            return $"{column} ILIKE {add(Like(value, wildcards, anchored: wildcards), NpgsqlDbType.Text)}";
        }

        private static string Like(string value, bool wildcards, bool anchored)
        {
            var escaped = value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            if (wildcards) escaped = escaped.Replace('*', '%').Replace('?', '_');
            return anchored ? escaped : "%" + escaped + "%";
        }

        private static bool? Yes(string value) => value.ToLowerInvariant() switch
        {
            "yes" or "true" or "with" or "1" => true,
            "no" or "false" or "without" or "0" => false,
            _ => null,
        };

        /// <summary>
        /// <c>&gt;x</c>, <c>&gt;=x</c>, <c>&lt;x</c>, <c>&lt;=x</c>, <c>a..b</c>, or a single value. A value is
        /// a span (a year, a day, a size unit): the parser returns where it starts and where the next one does.
        /// </summary>
        private static string? Range<T>(string value, Func<string, (T Start, T End)?> parse, Func<object, string> add, string column, string expected, out string? error)
            where T : notnull
        {
            var failed = false;
            string? Bound(string text, Func<(T Start, T End), string> build)
            {
                if (parse(text) is { } span) return build(span);
                failed = true;
                return null;
            }

            string? sql;
            if (value.Contains(".."))
            {
                var parts = value.Split("..", 2);
                var from = parts[0].Length == 0 ? "TRUE" : Bound(parts[0], s => $"{column} >= {add(s.Start)}");
                var to = parts[1].Length == 0 ? "TRUE" : Bound(parts[1], s => $"{column} < {add(s.End)}");
                sql = $"({from} AND {to})";
            }
            else if (value.StartsWith(">=")) sql = Bound(value[2..], s => $"{column} >= {add(s.Start)}");
            else if (value.StartsWith("<=")) sql = Bound(value[2..], s => $"{column} < {add(s.End)}");
            else if (value.StartsWith('>')) sql = Bound(value[1..], s => $"{column} >= {add(s.End)}");
            else if (value.StartsWith('<')) sql = Bound(value[1..], s => $"{column} < {add(s.Start)}");
            else sql = Bound(value, s => $"({column} >= {add(s.Start)} AND {column} < {add(s.End)})");

            error = failed ? $"use {expected}." : null;
            return failed ? null : sql;
        }

        private static (DateTime Start, DateTime End)? ParseDate(string value)
        {
            string[] formats = ["yyyy", "yyyy-MM", "yyyy-MM-dd"];
            for (var i = 0; i < formats.Length; i++)
            {
                if (DateTime.TryParseExact(value, formats[i], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
                {
                    start = DateTime.SpecifyKind(start, DateTimeKind.Utc);
                    return (start, i switch { 0 => start.AddYears(1), 1 => start.AddMonths(1), _ => start.AddDays(1) });
                }
            }
            return null;
        }

        // A size has no span of its own: "size:10mb" matches 10 MB up to just under 11.
        private static (long Start, long End)? ParseSize(string value)
        {
            var match = SizePattern().Match(value);
            if (!match.Success || !double.TryParse(match.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return null;
            var unit = match.Groups["unit"].Value.ToLowerInvariant() switch
            {
                "" or "b" => 1L,
                "k" or "kb" => 1L << 10,
                "m" or "mb" => 1L << 20,
                "g" or "gb" => 1L << 30,
                "t" or "tb" => 1L << 40,
                _ => 0L,
            };
            if (unit == 0 || number < 0 || number * unit > long.MaxValue / 2) return null;
            return ((long)(number * unit), (long)((number + 1) * unit));
        }

        [GeneratedRegex(@"^(?<neg>-)?(?<key>[A-Za-z]+):(?<value>.+)$")]
        private static partial Regex FilterToken();

        [GeneratedRegex(@"^(?<n>\d+(\.\d+)?)\s*(?<unit>[a-zA-Z]*)$")]
        private static partial Regex SizePattern();
    }
}
