using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Nunam.API.Auth;
using Nunam.Core.Data;

namespace Nunam.API.Services
{
    /// <summary>
    /// The MCP server's tools: <see cref="FileTools"/> for clients signed in with a personal access token,
    /// limited to the machines that token's user may see. Reading file text needs an admin's permission.
    /// </summary>
    [McpServerToolType]
    public sealed class McpTools
    {
        public const string ReadToolName = "read_file_text";
        private const int PageChars = 8000;

        public const string Instructions = """
            Nunam indexes the files on the computers in a home: documents with their text (scans read by OCR), photos and
            videos with a short AI description, and music. Use search_files to find files. Search for the words a file would
            contain, try other wording when results are thin, and narrow with filters in the query: type:document|image|video|audio,
            modified:2024 or modified:2023..2024, path:<folder text>, name:<file name>, ext:pdf, size:>10mb, machine:<name>,
            person:<name> (see list_people), rating:safe. A minus excludes: -path:WhatsApp. Name files by their path and machine.
            """;

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

        [McpServerTool(Name = "search_files", ReadOnly = true), Description(
            "Searches the indexed files by meaning and by keywords, like Nunam's search box, best matches first. The query can carry "
            + "filters such as type:document, modified:2024, path:Bills, person:Name. Returns each file's id, path, machine, type, "
            + "date and a snippet of its text or its image description.")]
        public static async Task<string> SearchFiles(
            RequestContext<CallToolRequestParams> context,
            [Description("Words to look for, with optional filters.")] string query,
            [Description("How many files to return, up to 25.")] int limit = 10,
            [Description("Also return images rated explicit.")] bool includeExplicit = false,
            CancellationToken cancellationToken = default)
        {
            var (tools, machines) = await ScopeAsync(context, cancellationToken);
            var outcome = await tools.SearchAsync(query, limit, machines, !includeExplicit, cancellationToken);
            if (outcome.Error is not null) return outcome.Error;
            return JsonSerializer.Serialize(new
            {
                total = outcome.Total,
                files = outcome.Files.Select(f => new
                {
                    id = f.Id,
                    path = f.Path,
                    machine = f.Machine,
                    type = f.FileType.ToString().ToLowerInvariant(),
                    modified = Date(f.ModifiedAt),
                    size = f.SizeBytes,
                    rating = f.Safety?.ToString().ToLowerInvariant(),
                    text = Clean(f.Snippet ?? f.Description),
                }),
            }, Json);
        }

        [McpServerTool(Name = "get_file", ReadOnly = true), Description(
            "A file's details: path, machine, type, size, dates, AI description, image rating, the named people in it, and how "
            + "many characters of text it has.")]
        public static async Task<string> GetFile(
            RequestContext<CallToolRequestParams> context,
            [Description("The file's id from search_files.")] Guid id,
            CancellationToken cancellationToken = default)
        {
            var (tools, machines) = await ScopeAsync(context, cancellationToken);
            var file = await tools.GetFileAsync(id, machines, cancellationToken);
            return file is null ? "No file with that id, or it isn't on a machine you may see." : JsonSerializer.Serialize(new
            {
                id = file.Id,
                path = file.Path,
                machine = file.Machine,
                type = file.Type.ToString().ToLowerInvariant(),
                extension = file.Extension,
                size = file.SizeBytes,
                created = Date(file.CreatedAt),
                modified = Date(file.ModifiedAt),
                description = file.Description,
                rating = file.Rating?.ToString().ToLowerInvariant(),
                people = file.People,
                textCharacters = file.TextLength,
            }, Json);
        }

        [McpServerTool(Name = ReadToolName, ReadOnly = true), Description(
            "Reads the text extracted from a file (OCR of scans and images included), 8000 characters a page.")]
        public static async Task<string> ReadFileText(
            RequestContext<CallToolRequestParams> context,
            [Description("The file's id from search_files.")] Guid id,
            [Description("Page to read, from 1.")] int page = 1,
            CancellationToken cancellationToken = default)
        {
            var services = context.Services!;
            var settings = await services.GetRequiredService<Assistant>().SettingsAsync(cancellationToken);
            if (!settings.McpReadsFiles) return "Reading file text is turned off on this Nunam server.";
            var (tools, machines) = await ScopeAsync(context, cancellationToken);
            var text = await tools.ReadTextAsync(id, page, PageChars, machines, cancellationToken);
            if (text is null) return "No file with that id, or it isn't on a machine you may see.";
            return JsonSerializer.Serialize(new { id = text.Id, name = text.Name, page = text.Page, pages = text.Pages, text = text.Text }, Json);
        }

        [McpServerTool(Name = "find_similar_images", ReadOnly = true), Description(
            "Images and videos that look like the given one, most alike first.")]
        public static Task<string> FindSimilarImages(
            RequestContext<CallToolRequestParams> context,
            [Description("The id of an image or video from search_files.")] Guid id,
            [Description("How many to return, up to 25.")] int limit = 10,
            CancellationToken cancellationToken = default) =>
            SearchFiles(context, "like:" + id.ToString(), limit, false, cancellationToken);

        [McpServerTool(Name = "list_machines", ReadOnly = true), Description("The computers whose files can be searched, for the machine: filter.")]
        public static async Task<string> ListMachines(RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken = default)
        {
            var (tools, machines) = await ScopeAsync(context, cancellationToken);
            var list = await tools.MachinesAsync(machines, cancellationToken);
            return JsonSerializer.Serialize(list.Select(m => new { name = m.Name, files = m.Files, lastIndexed = Date(m.LastIndexedAt) }), Json);
        }

        [McpServerTool(Name = "list_people", ReadOnly = true), Description("People named on the People page, with how many photos each is in, for the person: filter.")]
        public static async Task<string> ListPeople(RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken = default)
        {
            var (tools, machines) = await ScopeAsync(context, cancellationToken);
            var list = await tools.PeopleAsync(machines, cancellationToken);
            return JsonSerializer.Serialize(list.Select(p => new { name = p.Name, photos = p.Files }), Json);
        }

        /// <summary>Hides <see cref="ReadToolName"/> from clients while an admin hasn't allowed reading file text.</summary>
        public static McpRequestHandler<ListToolsRequestParams, ListToolsResult> HideReadingWhenOff(
            McpRequestHandler<ListToolsRequestParams, ListToolsResult> next) => async (context, cancellationToken) =>
            {
                var result = await next(context, cancellationToken);
                var db = context.Services!.GetRequiredService<NunamDbContext>();
                if (await db.AssistantSettings.AnyAsync(s => s.McpReadsFiles, cancellationToken)) return result;
                result.Tools = [.. result.Tools.Where(t => t.Name != ReadToolName)];
                return result;
            };

        private static async Task<(FileTools Tools, Guid[]? Machines)> ScopeAsync(RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
        {
            var services = context.Services!;
            var user = context.User ?? throw new InvalidOperationException("MCP tools need a signed-in user.");
            var machines = await services.GetRequiredService<MachineScope>().VisibleMachineIdsAsync(user, cancellationToken);
            return (services.GetRequiredService<FileTools>(), machines);
        }

        private static string? Date(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static string? Clean(string? text) =>
            text is null ? null : string.Join(' ', text.Replace("\uE000", "").Replace("\uE001", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
