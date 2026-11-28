using System.Text.RegularExpressions;

namespace Nunam.Core.AI
{
    /// <summary>
    /// A describe provider's include and exclude patterns, with an indexer's exclude-pattern rules: a
    /// pattern with <c>*</c> or <c>?</c> is a glob on the file name, anything else a case-insensitive
    /// substring of the path, with <c>\</c> read as <c>/</c>. The API applies the same rules in SQL
    /// with <see cref="ToLike"/>.
    /// </summary>
    public sealed class ProviderPathRules
    {
        private readonly Rule[] _include;
        private readonly Rule[] _exclude;

        public ProviderPathRules(IEnumerable<string> include, IEnumerable<string> exclude)
        {
            _include = [.. include.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Rule.Of)];
            _exclude = [.. exclude.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Rule.Of)];
        }

        public bool IsEmpty => _include.Length == 0 && _exclude.Length == 0;

        public bool Allows(string path)
        {
            var normalized = path.Replace('\\', '/');
            var name = normalized[(normalized.LastIndexOf('/') + 1)..];
            if (_exclude.Any(r => r.Matches(normalized, name))) return false;
            return _include.Length == 0 || _include.Any(r => r.Matches(normalized, name));
        }

        public static bool IsGlob(string pattern) => pattern.Contains('*') || pattern.Contains('?');

        /// <summary>
        /// The pattern as an <c>ILIKE</c> pattern with <c>\</c> as the escape: matched against the file
        /// name for a glob, or against the path with <c>/</c> separators otherwise.
        /// </summary>
        public static string ToLike(string pattern)
        {
            var escaped = pattern.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            return IsGlob(pattern)
                ? escaped.Replace('*', '%').Replace('?', '_')
                : "%" + escaped.Replace(@"\\", "/") + "%";
        }

        private sealed record Rule(string? Substring, Regex? Glob)
        {
            public static Rule Of(string pattern) => IsGlob(pattern)
                ? new Rule(null, new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline))
                : new Rule(pattern.Replace('\\', '/'), null);

            public bool Matches(string path, string name) =>
                Glob?.IsMatch(name) ?? path.Contains(Substring!, StringComparison.OrdinalIgnoreCase);
        }
    }
}
