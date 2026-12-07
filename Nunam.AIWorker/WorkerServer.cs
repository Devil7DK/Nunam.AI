using Nunam.Core.Agents;
using Nunam.Core.Entities;
using Nunam.Core.Jobs;

namespace Nunam.AIWorker
{
    /// <summary>The API calls the AI worker makes, signed in with its token.</summary>
    public sealed class WorkerServer(HttpClient http)
    {
        private const string Base = "api/agent/worker/";

        public Task<List<WorkerJob>> ClaimAsync(IndexJobKind kind, int batchSize, int contentCharLimit, CancellationToken ct) =>
            http.SendAsync<List<WorkerJob>>(HttpMethod.Post, Base + "jobs/claim", new WorkerClaimRequest(kind, batchSize, contentCharLimit), ct);

        /// <summary>
        /// One Describe job this provider may take, given the safety check the worker can run; with
        /// <paramref name="before"/>, only one none of those providers may take.
        /// </summary>
        public Task<List<WorkerJob>> ClaimDescribeAsync(Guid providerId, SafetyCheckMode safetyCheck, Guid[]? before, CancellationToken ct) =>
            http.SendAsync<List<WorkerJob>>(HttpMethod.Post, Base + "jobs/claim",
                new WorkerClaimRequest(IndexJobKind.Describe, 1, 0, providerId, safetyCheck, before), ct);

        public Task<WorkerSafetyCheck> SafetyCheckAsync(CancellationToken ct) =>
            http.SendAsync<WorkerSafetyCheck>(HttpMethod.Get, Base + "safety-check", null, ct);

        public Task CompleteAsync(List<WorkerJobResult> results, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, Base + "jobs/results", results, ct);

        public Task<List<WorkerDescribeProvider>> DescribeProvidersAsync(CancellationToken ct) =>
            http.SendAsync<List<WorkerDescribeProvider>>(HttpMethod.Get, Base + "describe-providers", null, ct);

        public Task ReportProviderStatusAsync(Guid providerId, string? error, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, Base + $"describe-providers/{providerId}/status", new DescribeProviderStatus(error), ct);

        public Task ReportFaceStatusAsync(string? error, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, Base + "faces/status", new WorkerFaceStatus(error), ct);

        public Task<StaleRecovery> RecoverAsync(IndexJobKind kind, int staleMinutes, int maxAttempts, CancellationToken ct) =>
            http.SendAsync<StaleRecovery>(HttpMethod.Post, Base + "jobs/recover", new WorkerRecoverRequest(kind, staleMinutes, maxAttempts), ct);
    }
}
