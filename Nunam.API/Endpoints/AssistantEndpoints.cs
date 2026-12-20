using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.API.Services;
using Nunam.Core.AI;
using Nunam.Core.Data;
using Nunam.Core.Entities;

namespace Nunam.API.Endpoints
{
    /// <summary>
    /// The Ask page: questions answered with files found by the assistant's searches, and, for users who
    /// keep them, their past conversations. The model is set by admins under <c>/api/ai/assistant</c>.
    /// </summary>
    public static class AssistantEndpoints
    {
        private const int TitleChars = 80;
        private const int ListedConversations = 100;

        public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder app)
        {
            var assistant = app.MapGroup("/api/assistant");
            assistant.MapGet("/", GetAsync);
            assistant.MapPut("/preferences", SavePreferencesAsync);
            assistant.MapPost("/ask", AskAsync)
                .WithSummary("Streams the answer as JSON lines: a search event per search, then answer, then saved when the conversation is kept.");
            assistant.MapGet("/conversations", ListAsync);
            assistant.MapGet("/conversations/{id:guid}", GetConversationAsync);
            assistant.MapDelete("/conversations/{id:guid}", DeleteAsync);
            assistant.MapDelete("/conversations", DeleteAllAsync);

            var admin = app.MapGroup("/api/ai/assistant").RequireAuthorization(Policies.Admin);
            admin.MapGet("/", GetSettingsAsync);
            admin.MapPut("/", SaveSettingsAsync);
            admin.MapPost("/test", TestAsync);
            return app;
        }

        private static async Task<AssistantInfo> GetAsync(ClaimsPrincipal user, NunamDbContext db, Assistant assistant, CancellationToken cancellationToken)
        {
            var settings = await assistant.SettingsAsync(cancellationToken);
            var userId = user.UserId();
            var keep = await db.Users.Where(u => u.Id == userId).Select(u => u.KeepAssistantHistory).FirstAsync(cancellationToken);
            return new AssistantInfo(settings.Enabled, settings.Model, keep);
        }

        /// <summary>Turning history off keeps what was saved; the page offers deleting it.</summary>
        private static async Task<AssistantInfo> SavePreferencesAsync(
            AssistantPreferences request, ClaimsPrincipal user, NunamDbContext db, Assistant assistant, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.KeepAssistantHistory, request.KeepHistory), cancellationToken);
            return await GetAsync(user, db, assistant, cancellationToken);
        }

        private static async Task AskAsync(
            AskRequest request, HttpContext http, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, Assistant assistant,
            IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken cancellationToken)
        {
            var question = request.Question?.Trim() ?? "";
            if (question.Length == 0 || question.Length > Assistant.MaxQuestionChars)
            {
                await TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["question"] = [$"Ask something of at most {Assistant.MaxQuestionChars} characters."],
                }).ExecuteAsync(http);
                return;
            }
            if (!(await assistant.SettingsAsync(cancellationToken)).Enabled)
            {
                await TypedResults.Problem("The assistant is turned off.", statusCode: StatusCodes.Status409Conflict).ExecuteAsync(http);
                return;
            }

            var userId = user.UserId();
            var keep = await db.Users.Where(u => u.Id == userId).Select(u => u.KeepAssistantHistory).FirstAsync(cancellationToken);
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);

            AssistantConversation? conversation = null;
            IReadOnlyList<AssistantTurn> history = request.History ?? [];
            if (request.ConversationId is { } id)
            {
                conversation = await db.AssistantConversations.AsTracking()
                    .FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);
                if (conversation is null)
                {
                    await TypedResults.NotFound().ExecuteAsync(http);
                    return;
                }
                history = await SavedTurnsAsync(db, id, machineIds, cancellationToken);
            }

            http.Response.ContentType = "application/x-ndjson";
            // nginx would otherwise hold the lines back until the answer is complete.
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Response.Headers.CacheControl = "no-store";
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            var options = json.Value.SerializerOptions;
            var searches = new List<string>();
            AssistantEvent? answer = null;
            await foreach (var e in assistant.AskAsync(question, history, machineIds, request.SafeSearch ?? true, cancellationToken))
            {
                if (e.Type == "search" && e.Query is not null) searches.Add(e.Query);
                if (e.Type == "answer") answer = e;
                await WriteAsync(http, e, options, cancellationToken);
            }

            if (answer is null || !keep) return;
            if (conversation is null)
            {
                // Keeping may have been turned on partway: the turns before it come along, without their files.
                var first = history.FirstOrDefault(t => t.Role == AssistantRole.User)?.Text ?? question;
                conversation = new AssistantConversation { UserId = userId, Title = first.Length <= TitleChars ? first : first[..TitleChars] + "…" };
                db.AssistantConversations.Add(conversation);
                foreach (var turn in history.TakeLast(Assistant.MaxHistoryTurns))
                {
                    var shown = turn.Text.IndexOf("\nShown: ", StringComparison.Ordinal);
                    db.AssistantMessages.Add(new AssistantMessage { ConversationId = conversation.Id, Role = turn.Role, Text = shown < 0 ? turn.Text : turn.Text[..shown] });
                }
            }
            conversation.UpdatedAt = DateTimeOffset.UtcNow;
            db.AssistantMessages.Add(new AssistantMessage { ConversationId = conversation.Id, Role = AssistantRole.User, Text = question });
            db.AssistantMessages.Add(new AssistantMessage
            {
                ConversationId = conversation.Id,
                Role = AssistantRole.Assistant,
                Text = answer.Message ?? "",
                Searches = [.. searches],
                Files = JsonSerializer.Serialize((answer.Files ?? []).Select(f => new SavedFile(f.File.Id, f.Reason)), options),
            });
            // The answer has been sent; saving it shouldn't be cut short by the browser closing the stream.
            await db.SaveChangesAsync(CancellationToken.None);
            await WriteAsync(http, new AssistantEvent("saved", ConversationId: conversation.Id), options, CancellationToken.None);
        }

        private static async Task WriteAsync(HttpContext http, AssistantEvent e, JsonSerializerOptions options, CancellationToken cancellationToken)
        {
            await http.Response.WriteAsync(JsonSerializer.Serialize(e, options) + "\n", cancellationToken);
            await http.Response.Body.FlushAsync(cancellationToken);
        }

        private record SavedFile(Guid Id, string? Reason);

        /// <summary>A saved conversation's turns for the model, each answer with the names of the files it showed.</summary>
        private static async Task<List<AssistantTurn>> SavedTurnsAsync(NunamDbContext db, Guid conversationId, Guid[]? machineIds, CancellationToken cancellationToken)
        {
            var messages = await MessagesAsync(db, conversationId, machineIds, cancellationToken);
            return [.. messages.Select(m => new AssistantTurn(m.Role, m.Files.Count == 0
                ? m.Text
                : m.Text + "\nShown: " + string.Join(", ", m.Files.Select(f => f.File.FileName))))];
        }

        private static async Task<List<ConversationMessage>> MessagesAsync(NunamDbContext db, Guid conversationId, Guid[]? machineIds, CancellationToken cancellationToken)
        {
            var rows = await db.AssistantMessages
                .Where(m => m.ConversationId == conversationId)
                .OrderBy(m => m.Created)
                .ToListAsync(cancellationToken);
            var saved = rows.ToDictionary(r => r.Id, r => r.Files is null ? [] : JsonSerializer.Deserialize<List<SavedFile>>(r.Files, JsonSerializerOptions.Web) ?? []);
            var ids = saved.Values.SelectMany(f => f).Select(f => f.Id).Distinct().ToList();
            // Looked up again, so a file deleted since, or on a machine no longer shared, drops out.
            var files = await db.Files
                .Where(f => ids.Contains(f.Id) && (machineIds == null || machineIds.Contains(f.MachineId)))
                .Select(f => new SearchResult(
                    f.Id, f.FileName, f.Path, f.Machine.Name, f.FileType, f.Extension, f.SizeBytes, f.FileModifiedAt,
                    null, f.Description, f.DescriptionModel, f.PreviewImage != null, null, null, f.Safety))
                .ToDictionaryAsync(f => f.Id, cancellationToken);
            return [.. rows.Select(r => new ConversationMessage(
                r.Role, r.Text, r.Searches,
                [.. saved[r.Id].Where(f => files.ContainsKey(f.Id)).Select(f => new AssistantFile(files[f.Id], f.Reason))],
                r.Created))];
        }

        private static async Task<List<ConversationSummary>> ListAsync(ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            return await db.AssistantConversations
                .Where(c => c.UserId == userId)
                .OrderByDescending(c => c.UpdatedAt)
                .Take(ListedConversations)
                .Select(c => new ConversationSummary(c.Id, c.Title, c.UpdatedAt))
                .ToListAsync(cancellationToken);
        }

        private static async Task<Results<Ok<ConversationDetails>, NotFound>> GetConversationAsync(
            Guid id, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            var conversation = await db.AssistantConversations.FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);
            if (conversation is null) return TypedResults.NotFound();
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            return TypedResults.Ok(new ConversationDetails(id, conversation.Title, await MessagesAsync(db, id, machineIds, cancellationToken)));
        }

        private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            var deleted = await db.AssistantConversations.Where(c => c.Id == id && c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
        }

        private static async Task<NoContent> DeleteAllAsync(ClaimsPrincipal user, NunamDbContext db, CancellationToken cancellationToken)
        {
            var userId = user.UserId();
            await db.AssistantConversations.Where(c => c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            return TypedResults.NoContent();
        }

        private static async Task<AssistantSettingsInfo> GetSettingsAsync(
            Assistant assistant, SecretProtector secrets, IOptions<AIOptions> ai, CancellationToken cancellationToken)
        {
            var s = await assistant.SettingsAsync(cancellationToken);
            return new AssistantSettingsInfo(s.Enabled, s.Kind, s.BaseUrl, ai.Value.BaseUrl, s.Model, s.ApiKeyProtected is not null,
                s.DisableReasoning, secrets.IsConfigured, s.AskReadsFiles, s.McpReadsFiles);
        }

        private static async Task<Results<Ok<AssistantSettingsInfo>, ValidationProblem>> SaveSettingsAsync(
            AssistantSettingsRequest request, ClaimsPrincipal user, NunamDbContext db, Assistant assistant, SecretProtector secrets,
            IOptions<AIOptions> ai, ILogger<Assistant> logger, CancellationToken cancellationToken)
        {
            var errors = new Dictionary<string, string[]>();
            if (!EnumNames.TryParse<AIProvider>(request.Kind, out var kind)) errors["kind"] = ["Use ollama or openAICompatible."];
            var url = request.BaseUrl?.Trim();
            if (!string.IsNullOrEmpty(url) && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")))
            {
                errors["baseUrl"] = ["Use an http or https address."];
            }
            var model = request.Model?.Trim() ?? "";
            if (model.Length is 0 or > 200) errors["model"] = ["Name the model, in at most 200 characters."];
            if (!string.IsNullOrEmpty(request.ApiKey) && !secrets.IsConfigured)
            {
                errors["apiKey"] = ["API keys can't be stored until the server has a secrets key (NUNAM_SECRETS_KEY)."];
            }
            if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

            var settings = await db.AssistantSettings.AsTracking().FirstOrDefaultAsync(cancellationToken);
            if (settings is null)
            {
                settings = new AssistantSettings();
                db.AssistantSettings.Add(settings);
            }
            settings.Enabled = request.Enabled;
            settings.Kind = kind;
            settings.BaseUrl = string.IsNullOrEmpty(url) ? null : url;
            settings.Model = model;
            settings.DisableReasoning = request.DisableReasoning;
            settings.AskReadsFiles = request.AskReadsFiles;
            settings.McpReadsFiles = request.McpReadsFiles;
            if (request.ApiKey is not null) settings.ApiKeyProtected = request.ApiKey.Length == 0 ? null : secrets.Protect(request.ApiKey.Trim());
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("{User} set the assistant to {Model} at {Url} ({State}); reading files: Ask {Ask}, MCP {Mcp}",
                user.Identity!.Name, model, assistant.BaseUrlOf(settings), request.Enabled ? "on" : "off", request.AskReadsFiles, request.McpReadsFiles);
            return TypedResults.Ok(await GetSettingsAsync(assistant, secrets, ai, cancellationToken));
        }

        /// <summary>Asks a sample question over everything the admin can see, without saving it.</summary>
        private static async Task<AssistantTestResult> TestAsync(ClaimsPrincipal user, MachineScope scope, Assistant assistant, CancellationToken cancellationToken)
        {
            var machineIds = await scope.VisibleMachineIdsAsync(user, cancellationToken);
            var watch = Stopwatch.StartNew();
            var searches = new List<string>();
            AssistantEvent? end = null;
            await foreach (var e in assistant.AskAsync("Where are my bills?", [], machineIds, true, cancellationToken))
            {
                if (e.Type == "search" && e.Query is not null) searches.Add(e.Query);
                else end = e;
            }
            return new AssistantTestResult(Math.Round(watch.Elapsed.TotalSeconds, 1), searches,
                end?.Type == "answer" ? end.Message : null, end?.Files?.Count ?? 0, end?.Type == "error" ? end.Message : null);
        }
    }
}
