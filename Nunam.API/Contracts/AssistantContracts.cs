using Nunam.Core.AI;
using Nunam.Core.Entities;

namespace Nunam.API.Contracts
{
    /// <param name="Available">Whether an admin has left the assistant on.</param>
    /// <param name="KeepHistory">Whether this user's conversations are saved.</param>
    public record AssistantInfo(bool Available, string Model, bool KeepHistory);

    public record AssistantPreferences(bool KeepHistory);

    /// <summary>An earlier turn, sent by the browser when the conversation isn't saved.</summary>
    public record AssistantTurn(AssistantRole Role, string Text);

    /// <param name="ConversationId">A saved conversation to continue; its turns come from the server, not <paramref name="History"/>.</param>
    /// <param name="SafeSearch">As in search: <c>false</c> lets images rated explicit be found.</param>
    public record AskRequest(string Question, IReadOnlyList<AssistantTurn>? History, Guid? ConversationId, bool? SafeSearch);

    public record AssistantFile(SearchResult File, string? Reason);

    /// <summary>
    /// One line of the answer stream: <c>search</c> for each search the assistant runs, <c>read</c> for each file it reads, then <c>answer</c>,
    /// then <c>saved</c> when the conversation is kept, or <c>error</c>.
    /// </summary>
    public record AssistantEvent(
        string Type, string? Query = null, int? Total = null, string? Message = null,
        IReadOnlyList<AssistantFile>? Files = null, Guid? ConversationId = null);

    public record ConversationSummary(Guid Id, string Title, DateTimeOffset UpdatedAt);

    public record ConversationMessage(AssistantRole Role, string Text, IReadOnlyList<string> Searches, IReadOnlyList<AssistantFile> Files, DateTimeOffset At);

    public record ConversationDetails(Guid Id, string Title, IReadOnlyList<ConversationMessage> Messages);

    /// <param name="DefaultBaseUrl">The server's own model address, used while <paramref name="BaseUrl"/> is empty.</param>
    /// <param name="AskReadsFiles">The Ask page's model may read the text of files it finds.</param>
    /// <param name="McpReadsFiles">MCP clients may read the text of files.</param>
    public record AssistantSettingsInfo(
        bool Enabled, AIProvider Kind, string? BaseUrl, string DefaultBaseUrl, string Model, bool HasApiKey, bool DisableReasoning,
        bool SecretsConfigured, bool AskReadsFiles, bool McpReadsFiles);

    /// <param name="ApiKey"><c>null</c> keeps the stored key; empty removes it.</param>
    public record AssistantSettingsRequest(
        bool Enabled, string Kind, string? BaseUrl, string Model, string? ApiKey, bool DisableReasoning, bool AskReadsFiles, bool McpReadsFiles);

    /// <summary>What the assistant did with a sample question.</summary>
    public record AssistantTestResult(double Seconds, IReadOnlyList<string> Searches, string? Message, int Files, string? Error);
}
