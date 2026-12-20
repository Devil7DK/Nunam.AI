using Microsoft.EntityFrameworkCore;
using Nunam.API.Contracts;
using Nunam.Core.Data;
using Nunam.Core.Entities;

namespace Nunam.API.Services
{
    /// <summary>
    /// What AI agents may do with the index, for the Ask page's model and for MCP clients alike: search,
    /// look a file up, read its text, and list the machines and people that filters name. Every call is
    /// limited to the machines the caller may see.
    /// </summary>
    public sealed class FileTools(NunamDbContext db, SearchService search)
    {
        public const int MaxSearchResults = 25;
        private const int MaxPeople = 200;

        public record SearchOutcome(List<SearchResult> Files, int Total, string? Error);

        public record FileInfo(
            Guid Id, string Name, string Path, string Machine, FileType Type, string? Extension, long? SizeBytes,
            DateTimeOffset? CreatedAt, DateTimeOffset? ModifiedAt, string? Description, ImageSafety? Rating,
            IReadOnlyList<string> People, int TextLength);

        public record TextPage(Guid Id, string Name, int Page, int Pages, string Text);

        public record MachineInfo(string Name, int Files, DateTimeOffset? LastIndexedAt);

        public record PersonInfo(string Name, int Files);

        /// <summary>Runs a search-box query; a mistake in it comes back as <see cref="SearchOutcome.Error"/> for the agent to fix.</summary>
        public async Task<SearchOutcome> SearchAsync(string query, int limit, Guid[]? machineIds, bool safeSearch, CancellationToken cancellationToken)
        {
            var request = new SearchRequest(query, null, null, null, null, null, null, null, Math.Clamp(limit, 1, MaxSearchResults), null, SafeSearch: safeSearch);
            var parsed = SearchRequestParser.Parse(request, out var errors);
            if (errors.Count > 0) return new([], 0, string.Join(" ", errors.SelectMany(e => e.Value)));
            try
            {
                var response = await search.SearchAsync(parsed, machineIds, cancellationToken);
                return new([.. response.Results], response.Total, null);
            }
            catch (SemanticSearchUnavailableException)
            {
                var keyword = SearchRequestParser.Parse(request with { Mode = nameof(SearchMode.Keyword) }, out _);
                var response = await search.SearchAsync(keyword, machineIds, cancellationToken);
                return new([.. response.Results], response.Total, null);
            }
            catch (SearchSyntaxException ex)
            {
                return new([], 0, "The query has a mistake: " + ex.Message);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.InvalidRegularExpression or Npgsql.PostgresErrorCodes.QueryCanceled)
            {
                return new([], 0, "That search couldn't run: " + ex.MessageText + ". Try plainer words.");
            }
        }

        public Task<FileInfo?> GetFileAsync(Guid id, Guid[]? machineIds, CancellationToken cancellationToken) =>
            Visible(machineIds).Where(f => f.Id == id)
                .Select(f => new FileInfo(
                    f.Id, f.FileName, f.Path, f.Machine.Name, f.FileType, f.Extension, f.SizeBytes, f.FileCreatedAt, f.FileModifiedAt,
                    f.Description, f.Safety,
                    f.Faces.Where(x => x.Person != null && x.Person.Name != null && !x.Person.Hidden).Select(x => x.Person!.Name!).Distinct().ToList(),
                    f.Content == null ? 0 : f.Content.Length))
                .FirstOrDefaultAsync(cancellationToken);

        /// <summary>One page of a file's extracted text (OCR included); <c>null</c> when the file isn't visible.</summary>
        public async Task<TextPage?> ReadTextAsync(Guid id, int page, int pageChars, Guid[]? machineIds, CancellationToken cancellationToken)
        {
            var file = await Visible(machineIds).Where(f => f.Id == id)
                .Select(f => new { f.FileName, Length = f.Content == null ? 0 : f.Content.Length })
                .FirstOrDefaultAsync(cancellationToken);
            if (file is null) return null;
            var pages = Math.Max(1, (file.Length + pageChars - 1) / pageChars);
            var index = Math.Clamp(page, 1, pages);
            var start = (index - 1) * pageChars;
            // Substring in SQL, so a long document isn't read whole for one page.
            var text = file.Length == 0 ? "" : await db.Files.Where(f => f.Id == id)
                .Select(f => f.Content!.Substring(start, pageChars))
                .FirstAsync(cancellationToken);
            return new TextPage(id, file.FileName, index, pages, text);
        }

        public Task<List<MachineInfo>> MachinesAsync(Guid[]? machineIds, CancellationToken cancellationToken) =>
            db.Machines.Where(m => machineIds == null || machineIds.Contains(m.Id))
                .OrderBy(m => m.Name)
                .Select(m => new MachineInfo(m.Name, m.Files.Count(), m.Files.Max(f => (DateTimeOffset?)f.IndexedAt)))
                .ToListAsync(cancellationToken);

        /// <summary>Named people with photos on the caller's machines, most photographed first.</summary>
        public Task<List<PersonInfo>> PeopleAsync(Guid[]? machineIds, CancellationToken cancellationToken) =>
            db.People.Where(p => p.Name != null && !p.Hidden)
                .Select(p => new
                {
                    p.Name,
                    Files = db.Faces.Where(f => f.PersonId == p.Id && (machineIds == null || machineIds.Contains(f.File.MachineId)))
                        .Select(f => f.FileId).Distinct().Count(),
                })
                .Where(p => p.Files > 0)
                .OrderByDescending(p => p.Files)
                .Take(MaxPeople)
                .Select(p => new PersonInfo(p.Name!, p.Files))
                .ToListAsync(cancellationToken);

        private IQueryable<IndexedFile> Visible(Guid[]? machineIds) =>
            db.Files.Where(f => machineIds == null || machineIds.Contains(f.MachineId));
    }
}
