using Microsoft.Extensions.Logging;
using Nunam.Core.AI;
using Nunam.Core.AI.Faces;
using Nunam.Core.AI.Safety;
using Nunam.Core.Entities;
using Nunam.Core.Management;

namespace Nunam.Core.Agents
{
    public record EnrollRequest(string Code, string Hostname, string? Name, string OperatingSystem);

    public record EnrollResponse(Guid MachineId, string Name, string Token);

    /// <param name="Name">The name the machine's own settings give it; null keeps the one it has.</param>
    public record IndexerHelloRequest(string Hostname, string? Name);

    public record IndexerHelloResponse(Guid MachineId, string Name);

    public record IndexerSettingsResponse(RemoteIndexerSettings? Settings, int? Revision);

    public record CountResponse(int Count);

    public record ObservedFile(string Path, long SizeBytes, DateTimeOffset ModifiedAt);

    public record ScanBatchRequest(List<ObservedFile> Files);

    public record IndexedPathPage(List<string> Paths, string? Next);

    public record EnqueueParseRequest(List<string> Paths);

    /// <param name="Separator">The machine's directory separator: each path also removes everything under it.</param>
    public record RemoveFilesRequest(List<string> Paths, char Separator);

    public record ClaimRequest(int BatchSize);

    public record ClaimedParseJob(Guid Id, string Path, int Attempts);

    public record RecoverRequest(int StaleMinutes, int MaxAttempts);

    /// <summary>What becomes of a claimed job.</summary>
    public enum JobOutcome
    {
        Done,
        Failed,
        /// <summary>Back to the queue, the attempt counted.</summary>
        Retry,
        /// <summary>Back to the queue, the attempt not counted: the job wasn't to blame.</summary>
        Returned,
    }

    /// <param name="File">The parsed file when done; when failed, optionally just its name, size and dates.</param>
    public record ParseResult(JobOutcome Outcome, IndexJobStage Stage, string? Error, ParsedFile? File);

    /// <param name="Metadata">JSON object, or null.</param>
    /// <param name="NeedsDescribe">Whether the vision model should describe <paramref name="PreviewImage"/>.</param>
    /// <param name="Safety">The preview's rating, when the indexer checks them.</param>
    public record ParsedFile(
        string FileName, string Extension, long SizeBytes, FileType FileType,
        DateTimeOffset CreatedAt, DateTimeOffset ModifiedAt,
        string? Content, string? Metadata, byte[]? PreviewImage, bool NeedsDescribe, SafetyVerdict? Safety = null,
        string? MediaType = null);

    public record PendingCommand(Guid Id, IndexerCommandKind Kind, string RequestedBy);

    public record IndexerPollResponse(List<PendingCommand> Commands, int? SettingsRevision);

    public record CommandResult(IndexerCommandStatus Status, string Result);

    public record IndexerStatusReport(
        DateTimeOffset ProcessStartedAt, DateTimeOffset StartedAt, string Version, string OperatingSystem,
        string ServiceAccount, IndexerState State, bool RemoteManagement, int? AppliedRevision,
        DateTimeOffset? ScanStartedAt, DateTimeOffset? ScanFinishedAt,
        List<ConfigEntry> Config, List<WatchPathReport> WatchPaths);

    public record LogRecord(DateTimeOffset At, LogLevel Level, string Category, string Message, string? Exception);

    /// <param name="ContentCharLimit">Content is cut to this many characters before it is sent.</param>
    /// <param name="ProviderId">For Describe: only jobs this provider may take, by its patterns and safety limit.</param>
    /// <param name="SafetyCheck">
    /// The ratings the worker can give before describing: unrated images, or ones only the local
    /// classifier rated when a provider needs the vision model's rating, are claimable as well.
    /// </param>
    /// <param name="Before">
    /// For Describe: available providers ranked ahead of <paramref name="ProviderId"/>. Only a job none
    /// of them may take is claimed, so a provider that isn't due yet still gets what they can't see.
    /// </param>
    public record WorkerClaimRequest(IndexJobKind Kind, int BatchSize, int ContentCharLimit,
        Guid? ProviderId = null, SafetyCheckMode SafetyCheck = SafetyCheckMode.Off, Guid[]? Before = null);

    public record WorkerJob(
        Guid Id, int Attempts, string Path, string FileName, string? Extension,
        string? Description, string? Content, byte[]? PreviewImage,
        ImageSafety? Safety = null, SafetySource? SafetySource = null);

    /// <param name="QueueEmbed">Queue the file's Embed job, which a Describe job does once it is settled.</param>
    /// <param name="Usage">For a Describe job the worker sent to a provider: which one, and what it was billed.</param>
    /// <param name="EmptyAttempts">Providers that answered this job with nothing before <paramref name="Usage"/>'s took it over.</param>
    /// <param name="Safety">A rating the worker gave the preview while handling the job, whatever the outcome.</param>
    /// <param name="Faces">For a Faces job: every face found in the preview, none being an answer too.</param>
    public record WorkerJobResult(Guid Id, JobOutcome Outcome, string? Error, string? Description, float[]? Embedding, bool QueueEmbed,
        DescribeUsageReport? Usage = null, IReadOnlyList<DescribeUsageReport>? EmptyAttempts = null, SafetyVerdict? Safety = null,
        IReadOnlyList<FaceFinding>? Faces = null);

    /// <summary>Whether the worker could load the face models; <paramref name="Error"/> says why not.</summary>
    public record WorkerFaceStatus(string? Error);

    public record DescribeUsageReport(Guid ProviderId, long InputTokens, long OutputTokens);

    /// <summary>A describe provider the worker may use now: enabled and, if it has a budget, with some left.</summary>
    /// <param name="BudgetRemainingUsd"><c>null</c> without a budget.</param>
    public record WorkerDescribeProvider(
        Guid Id, string Name, AIProvider Kind, string BaseUrl, string? ApiKey, string Model, string? Prompt,
        int MaxOutputTokens, bool DisableReasoning, int Priority, int Concurrency, bool TakesOverflow,
        decimal InputPricePerMillion, decimal OutputPricePerMillion, decimal? BudgetRemainingUsd,
        string[]? IncludePatterns = null, string[]? ExcludePatterns = null, ImageSafety? MaxSafety = null, bool RequireVisionCheck = false)
    {
        /// <summary>Whether the settings match apart from the remaining budget; arrays compared by content.</summary>
        public bool SameSettingsAs(WorkerDescribeProvider other) =>
            this with { BudgetRemainingUsd = null, IncludePatterns = null, ExcludePatterns = null }
                == other with { BudgetRemainingUsd = null, IncludePatterns = null, ExcludePatterns = null }
            && (IncludePatterns ?? []).SequenceEqual(other.IncludePatterns ?? [])
            && (ExcludePatterns ?? []).SequenceEqual(other.ExcludePatterns ?? []);

        public ProviderPathRules PathRules() => new(IncludePatterns ?? [], ExcludePatterns ?? []);

        /// <summary>Whether this provider may see an image with this rating, judged by the given check.</summary>
        public bool MaySee(ImageSafety? safety, SafetySource? source) =>
            MaxSafety is not { } max
            || (safety is { } s && s <= max && (!RequireVisionCheck || source == Entities.SafetySource.Vision));
    }

    /// <summary>A provider's latest failure as the worker saw it; <c>null</c> once it works again.</summary>
    public record DescribeProviderStatus(string? Error);

    /// <summary>How the AI worker rates images before describing them.</summary>
    public record WorkerSafetyCheck(SafetyCheckMode Mode, AIProvider VisionKind, string? VisionBaseUrl, string? VisionModel);

    /// <summary>Bytes of an indexed file someone opened in the UI, for the indexer to upload.</summary>
    public record FileReadRequest(Guid Id, string Path, long Offset, int Length);

    public record FileReadFailure(string Error);

    public static class FileReadHeaders
    {
        /// <summary>On a chunk upload: the length of the whole file it is part of.</summary>
        public const string FileLength = "X-Nunam-File-Length";
    }

    public record WorkerRecoverRequest(IndexJobKind Kind, int StaleMinutes, int MaxAttempts);
}
