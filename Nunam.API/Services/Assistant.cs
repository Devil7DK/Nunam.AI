using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Nunam.API.Contracts;
using Nunam.Core.AI;
using Nunam.Core.Data;
using Nunam.Core.Entities;

namespace Nunam.API.Services
{
    /// <summary>
    /// The Ask page: a chat model that finds files by running searches the way a person would in the
    /// search box, then names the files that answer the question. It only ever sees what those searches
    /// return, and only files they returned are shown, so it can't point at a file the user can't see.
    /// </summary>
    public sealed class Assistant(
        NunamDbContext db, FileTools tools, SecretProtector secrets, IOptions<AIOptions> ai, ILogger<Assistant> logger)
    {
        public const int MaxQuestionChars = 2000;
        public const int MaxHistoryTurns = 12;
        private const int MaxSteps = 6;
        private const int ResultsPerSearch = 8;
        private const int MaxShown = 10;
        private const int TextChars = 240;
        private const int PageChars = 6000;
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private static readonly AIFunctionDeclaration SearchTool = AIFunctionFactory.CreateDeclaration(
            "search_files",
            "Searches the indexed files by meaning and by keywords, like the search box. Returns up to 8 files, best first, with a ref to show them by.",
            JsonDocument.Parse("""
                {
                  "type": "object",
                  "properties": {
                    "query": { "type": "string", "description": "Words to look for, with optional filters such as type:document or modified:2024." }
                  },
                  "required": ["query"]
                }
                """).RootElement);

        private static readonly AIFunctionDeclaration ReadTool = AIFunctionFactory.CreateDeclaration(
            "read_file_text",
            "Reads the text of a file from search results (OCR of scans included), a page of about 6000 characters at a time.",
            JsonDocument.Parse("""
                {
                  "type": "object",
                  "properties": {
                    "ref": { "type": "string", "description": "The file's ref from search results, such as F3." },
                    "page": { "type": "integer", "description": "Page to read, from 1." }
                  },
                  "required": ["ref"]
                }
                """).RootElement);

        private static readonly AIFunctionDeclaration ShowTool = AIFunctionFactory.CreateDeclaration(
            "show_files",
            "Ends the turn: shows the user a short message and the files that match, best first.",
            JsonDocument.Parse("""
                {
                  "type": "object",
                  "properties": {
                    "message": { "type": "string", "description": "A short reply to the user. When they asked a question, the answer itself, such as an amount or a date." },
                    "files": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "properties": {
                          "ref": { "type": "string", "description": "The file's ref from search results, such as F3." },
                          "reason": { "type": "string", "description": "Why it matches, in a few words." }
                        },
                        "required": ["ref"]
                      }
                    }
                  },
                  "required": ["message", "files"]
                }
                """).RootElement);

        public async Task<AssistantSettings> SettingsAsync(CancellationToken cancellationToken) =>
            await db.AssistantSettings.FirstOrDefaultAsync(cancellationToken) ?? new AssistantSettings();

        public string BaseUrlOf(AssistantSettings settings) =>
            string.IsNullOrWhiteSpace(settings.BaseUrl) ? ai.Value.BaseUrl : settings.BaseUrl;

        /// <summary>
        /// Answers one question: searches until the model shows files or runs out of steps. Earlier turns
        /// give follow-ups ("only the ones from 2023") their context.
        /// </summary>
        public async IAsyncEnumerable<AssistantEvent> AskAsync(
            string question, IReadOnlyList<AssistantTurn> history, Guid[]? machineIds, bool safeSearch,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var settings = await SettingsAsync(cancellationToken);
            string? apiKey = null;
            if (settings.ApiKeyProtected is { } stored && (apiKey = secrets.Unprotect(stored)) is null)
            {
                yield return new AssistantEvent("error", Message: "The assistant's API key can't be read with this server's secrets key. An admin has to enter it again.");
                yield break;
            }
            using var client = VisionClients.Create(settings.Kind, BaseUrlOf(settings), apiKey, settings.Model, Timeout);

            var messages = new List<ChatMessage> { new(ChatRole.System, Prompt(settings.AskReadsFiles)) };
            foreach (var turn in history.TakeLast(MaxHistoryTurns))
            {
                messages.Add(new ChatMessage(turn.Role == AssistantRole.User ? ChatRole.User : ChatRole.Assistant, Shorten(turn.Text, MaxQuestionChars)));
            }
            messages.Add(new ChatMessage(ChatRole.User, question));

            var seen = new Dictionary<string, SearchResult>(StringComparer.OrdinalIgnoreCase);
            List<SearchResult> last = [];
            for (var step = 0; step < MaxSteps; step++)
            {
                var lastStep = step == MaxSteps - 1;
                // Not every server honours a required tool, so the last step also offers nothing else and says why.
                if (lastStep) messages.Add(new ChatMessage(ChatRole.System, "No more searching: call show_files now with the best files found so far."));
                var options = new ChatOptions
                {
                    Tools = lastStep ? [ShowTool] : settings.AskReadsFiles ? [SearchTool, ReadTool, ShowTool] : [SearchTool, ShowTool],
                    ToolMode = lastStep ? ChatToolMode.RequireSpecific(ShowTool.Name) : ChatToolMode.Auto,
                    Temperature = 0.2f,
                    MaxOutputTokens = 1024,
                    Reasoning = settings.DisableReasoning ? new ReasoningOptions { Effort = ReasoningEffort.None } : null,
                };

                ChatResponse response;
                string? failure = null;
                try
                {
                    response = await client.GetResponseAsync(messages, options, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "The assistant's model ({Model}) failed", settings.Model);
                    failure = "The assistant's model didn't answer: " + ex.Message;
                    response = new ChatResponse();
                }
                if (failure is not null)
                {
                    yield return new AssistantEvent("error", Message: failure);
                    yield break;
                }
                messages.AddMessages(response);

                var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
                if (calls.Count == 0 && string.IsNullOrWhiteSpace(response.Text) && step < MaxSteps - 1)
                {
                    // Small local models sometimes stop with nothing after reading a file; asking again gets the answer.
                    logger.LogDebug("{Model} sent an empty reply; asking for show_files", settings.Model);
                    messages.Add(new ChatMessage(ChatRole.System, "Your reply was empty. Call show_files now, with the answer in its message."));
                    continue;
                }
                if (calls.Count == 0)
                {
                    // A model that answers in plain text has still searched; show what the last search found.
                    yield return Answer(response.Text, [.. last.Take(5).Select(f => new AssistantFile(f, null))]);
                    yield break;
                }

                var results = new List<AIContent>();
                foreach (var call in calls)
                {
                    if (call.Name == ShowTool.Name)
                    {
                        yield return Answer(Text(call, "message"), ShownFiles(call, seen));
                        yield break;
                    }
                    if (call.Name == ReadTool.Name && settings.AskReadsFiles)
                    {
                        var key = Text(call, "ref")?.Trim() ?? "";
                        if (!seen.TryGetValue(key, out var target))
                        {
                            results.Add(new FunctionResultContent(call.CallId, $"No file has the ref {key}; use a ref from search results."));
                            continue;
                        }
                        var number = int.TryParse(Text(call, "page"), out var n) ? n : 1;
                        var page = await tools.ReadTextAsync(target.Id, number, PageChars, machineIds, cancellationToken);
                        yield return new AssistantEvent("read", Query: target.FileName);
                        results.Add(new FunctionResultContent(call.CallId, page is null
                            ? "That file can't be read."
                            : JsonSerializer.Serialize(new { @ref = key, name = page.Name, page = page.Page, pages = page.Pages, text = page.Text }, Json)));
                        continue;
                    }
                    if (call.Name != SearchTool.Name)
                    {
                        results.Add(new FunctionResultContent(call.CallId, $"There is no tool named {call.Name}."));
                        continue;
                    }

                    var query = Shorten(Text(call, "query") ?? "", SearchRequestParser.MaxQueryChars);
                    var (found, total, error) = await tools.SearchAsync(query, ResultsPerSearch, machineIds, safeSearch, cancellationToken);
                    yield return new AssistantEvent("search", Query: query, Total: total);
                    if (error is not null)
                    {
                        results.Add(new FunctionResultContent(call.CallId, error));
                        continue;
                    }
                    last = found;
                    var listed = found.Select(f =>
                    {
                        var key = seen.FirstOrDefault(s => s.Value.Id == f.Id).Key;
                        if (key is null)
                        {
                            key = "F" + (seen.Count + 1).ToString(CultureInfo.InvariantCulture);
                            seen[key] = f;
                        }
                        return new
                        {
                            @ref = key,
                            name = f.FileName,
                            folder = Folder(f.Path),
                            machine = f.Machine,
                            type = f.FileType.ToString().ToLowerInvariant(),
                            modified = f.ModifiedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            text = Shorten(Clean(f.Snippet ?? f.Description), TextChars),
                        };
                    });
                    results.Add(new FunctionResultContent(call.CallId, JsonSerializer.Serialize(new { total, files = listed }, Json)));
                }
                messages.Add(new ChatMessage(ChatRole.Tool, results));
            }

            yield return Answer("Here is what the last search found.", [.. last.Take(5).Select(f => new AssistantFile(f, null))]);
        }

        /// <summary>The files the model picked, by the refs its searches handed out; anything else it names is dropped.</summary>
        private static List<AssistantFile> ShownFiles(FunctionCallContent call, Dictionary<string, SearchResult> seen)
        {
            var shown = new List<AssistantFile>();
            if (Argument(call, "files") is not { } value) return shown;
            var element = value switch
            {
                JsonElement e when e.ValueKind == JsonValueKind.String => TryParse(e.GetString()),
                JsonElement e => e,
                string s => TryParse(s),
                _ => JsonSerializer.SerializeToElement(value),
            };
            if (element is not { ValueKind: JsonValueKind.Array } list) return shown;
            foreach (var item in list.EnumerateArray())
            {
                var key = item.ValueKind == JsonValueKind.String ? item.GetString()
                    : item.ValueKind == JsonValueKind.Object && item.TryGetProperty("ref", out var r) ? r.ToString() : null;
                var reason = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("reason", out var why) ? why.ToString() : null;
                if (key is null || !seen.TryGetValue(key.Trim(), out var file) || shown.Any(s => s.File.Id == file.Id)) continue;
                shown.Add(new AssistantFile(file, string.IsNullOrWhiteSpace(reason) ? null : Shorten(reason, 300)));
                if (shown.Count == MaxShown) break;
            }
            return shown;

            static JsonElement? TryParse(string? json)
            {
                try { return json is null ? null : JsonDocument.Parse(json).RootElement; }
                catch (JsonException) { return null; }
            }
        }

        private static AssistantEvent Answer(string? message, List<AssistantFile> files) => new(
            "answer",
            Message: string.IsNullOrWhiteSpace(message) ? (files.Count > 0 ? "These look like what you asked for." : "I couldn't find anything that fits.") : message.Trim(),
            Files: files);

        private static object? Argument(FunctionCallContent call, string name) =>
            call.Arguments is { } args && args.TryGetValue(name, out var value) ? value : null;

        private static string? Text(FunctionCallContent call, string name) =>
            Argument(call, name) switch
            {
                null => null,
                JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
                JsonElement e => e.ToString(),
                var other => other.ToString(),
            };

        private static string Folder(string path)
        {
            var cut = path.LastIndexOfAny(['/', '\\']);
            return cut > 0 ? path[..cut] : path;
        }

        /// <summary>Drops the snippet's highlight markers and runs of whitespace.</summary>
        private static string Clean(string? text) =>
            string.Join(' ', (text ?? "").Replace("\uE000", "").Replace("\uE001", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "…";

        private static string Prompt(bool canRead) => $"""
            You are Nunam's file finder. The user's files from the computers in their home are indexed: documents with
            their text (scanned pages read by OCR), photos and videos with a short AI description, and music. Your job is
            to find the files the user means. Today is {DateTime.Now:yyyy-MM-dd}.

            - Always call search_files before answering. Search for the words the file itself would contain, or that a
              description of it would use, not the request word for word. "Where are my bills" → "electricity bill amount
              due", then "invoice", "receipt". "Land documents" → "sale deed", "patta", "property survey number".
            - Try two to four different searches when the first finds little or the wrong things: synonyms, document
              titles, and other languages the files may be written in.
            - Don't add a year, month or place the user didn't give. "My March bill" means the latest March one found.
            - Stop searching once you have what was asked for.
            - Filters can be added to a query: type:document, type:image, type:video or type:audio; modified:2024,
              modified:2024-03 or modified:2023..2024; path:Bills for text in the folder path; ext:pdf; size:>10mb;
              person:Name for photos of someone named on the People page. A minus excludes: -path:WhatsApp.
            - Results list each file's ref (F1, F2, …), name, folder, machine, date and some of its text or description.
              Judge from those which files match.
            {(canRead
                ? "- When the user asks something a file's text would answer (an amount, a date, a number), call read_file_text\n  on the likeliest files and answer from what they say, naming the file. Say so when the text doesn't answer it."
                : "- You can't read whole files, only what search results show. If the user asks what a file says, show the file\n  and say the answer is in it.")}
            - Finish by calling show_files with the files that match, best first, at most ten, each with a few words on
              why, and a short message. If nothing fits, call show_files with no files and say what you tried.
            - Never mention a file that wasn't in the results, and don't invent what a file says. Keep the message to one
              or two sentences, in the user's language.
            """;
    }
}
