using Nunam.Core.Agents;
using Nunam.Core.Jobs;

namespace Nunam.Indexer.Server
{
    /// <summary>The API calls an indexer makes, signed in with its machine token.</summary>
    /// <param name="uploads">For file uploads, which last as long as the person reading them takes.</param>
    public sealed class IndexerServer(HttpClient http, HttpClient uploads)
    {
        private const string Base = "api/agent/indexer/";

        public Task<IndexerHelloResponse> HelloAsync(IndexerHelloRequest request, CancellationToken ct) =>
            http.SendAsync<IndexerHelloResponse>(HttpMethod.Post, Base + "hello", request, ct);

        public Task<IndexerSettingsResponse> GetSettingsAsync(CancellationToken ct) =>
            http.SendAsync<IndexerSettingsResponse>(HttpMethod.Get, Base + "settings", null, ct);

        public Task<IndexerPollResponse> PollAsync(CancellationToken ct) =>
            http.SendAsync<IndexerPollResponse>(HttpMethod.Get, Base + "poll", null, ct);

        public Task ReportStatusAsync(IndexerStatusReport report, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Put, Base + "status", report, ct);

        public Task CompleteCommandAsync(Guid id, CommandResult result, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, $"{Base}commands/{id}", result, ct);

        public Task StoreLogsAsync(List<LogRecord> records, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, Base + "logs", records, ct);

        public async Task<int> ScanAsync(List<ObservedFile> files, CancellationToken ct) =>
            (await http.SendAsync<CountResponse>(HttpMethod.Post, Base + "scan", new ScanBatchRequest(files), ct)).Count;

        public Task<IndexedPathPage> ListPathsAsync(string? after, int limit, CancellationToken ct) =>
            http.SendAsync<IndexedPathPage>(HttpMethod.Get,
                $"{Base}files?limit={limit}{(after is null ? "" : "&after=" + Uri.EscapeDataString(after))}", null, ct);

        public async Task<int> RemoveAsync(List<string> paths, CancellationToken ct) =>
            (await http.SendAsync<CountResponse>(HttpMethod.Post, Base + "files/remove",
                new RemoveFilesRequest(paths, Path.DirectorySeparatorChar), ct)).Count;

        public async Task<int> EnqueueParseAsync(List<string> paths, CancellationToken ct) =>
            (await http.SendAsync<CountResponse>(HttpMethod.Post, Base + "parse-jobs", new EnqueueParseRequest(paths), ct)).Count;

        public Task<List<ClaimedParseJob>> ClaimParseJobsAsync(int batchSize, CancellationToken ct) =>
            http.SendAsync<List<ClaimedParseJob>>(HttpMethod.Post, Base + "parse-jobs/claim", new ClaimRequest(batchSize), ct);

        public Task<StaleRecovery> RecoverParseJobsAsync(int staleMinutes, int maxAttempts, CancellationToken ct) =>
            http.SendAsync<StaleRecovery>(HttpMethod.Post, Base + "parse-jobs/recover", new RecoverRequest(staleMinutes, maxAttempts), ct);

        public async Task<int> RetryFailedAsync(CancellationToken ct) =>
            (await http.SendAsync<CountResponse>(HttpMethod.Post, Base + "parse-jobs/retry-failed", null, ct)).Count;

        /// <summary>Waits until someone opens a file of this machine; empty when none did for a while.</summary>
        public Task<List<FileReadRequest>> WaitForFileReadsAsync(CancellationToken ct) =>
            http.SendAsync<List<FileReadRequest>>(HttpMethod.Get, Base + "file-reads", null, ct);

        /// <summary>Uploads <paramref name="length"/> bytes from the stream's position.</summary>
        public async Task SendFileChunkAsync(Guid id, Stream content, long length, long fileLength, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}file-reads/{id}") { Content = new RangeContent(content, length) };
            request.Headers.Add(FileReadHeaders.FileLength, fileLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var response = await uploads.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
        }

        public Task FailFileReadAsync(Guid id, string error, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, $"{Base}file-reads/{id}/failure", new FileReadFailure(error), ct);

        public Task CompleteParseJobAsync(Guid id, ParseResult result, CancellationToken ct) =>
            http.SendAsync(HttpMethod.Post, $"{Base}parse-jobs/{id}/result", result, ct);
    }

    /// <summary>A fixed number of bytes from a stream, which stays open.</summary>
    internal sealed class RangeContent : HttpContent
    {
        private readonly Stream _source;
        private readonly long _length;

        public RangeContent(Stream source, long length)
        {
            _source = source;
            _length = length;
            Headers.ContentType = new("application/octet-stream");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
        {
            var buffer = new byte[81920];
            for (var left = _length; left > 0;)
            {
                var read = await _source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken);
                if (read == 0) throw new IOException("The file got shorter while it was being sent.");
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                left -= read;
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
