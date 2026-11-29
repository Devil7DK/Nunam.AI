using System.Net;
using Microsoft.Extensions.Options;
using Nunam.Core.Agents;
using Nunam.Indexer.Indexing;
using Nunam.Indexer.Server;

namespace Nunam.Indexer.Workers
{
    /// <summary>
    /// Uploads the parts of files people play or download in the UI. The server holds a request open
    /// until someone opens a file of this machine, so nothing is read until then.
    /// </summary>
    public class FileServeWorker(
        IndexerServer server, IndexScope scope, IOptions<IndexerOptions> options, ILogger<FileServeWorker> logger) : BackgroundService
    {
        private const int MaxConcurrentReads = 8;
        private static readonly TimeSpan MaxUploadTime = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan OldServerRetry = TimeSpan.FromMinutes(10);

        private readonly SemaphoreSlim _slots = new(MaxConcurrentReads);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!options.Value.ServeFiles)
            {
                logger.LogInformation("Playing and downloading this machine's files from the UI is off (Indexer:ServeFiles)");
                return;
            }

            var backoff = MinBackoff;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var requests = await server.WaitForFileReadsAsync(stoppingToken);
                    backoff = MinBackoff;
                    foreach (var request in requests)
                    {
                        await _slots.WaitAsync(stoppingToken);
                        _ = ServeAsync(request, stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    logger.LogInformation("The server is too old to play or download files; asking again in {Minutes} minutes", OldServerRetry.TotalMinutes);
                    await DelayAsync(OldServerRetry, stoppingToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Waiting for file reads failed, retrying in {Seconds} s: {Error}", backoff.TotalSeconds, ex.Message);
                    await DelayAsync(backoff, stoppingToken);
                    backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
                }
            }
        }

        private async Task ServeAsync(FileReadRequest request, CancellationToken stoppingToken)
        {
            try
            {
                if (!scope.Allows(request.Path, out var reason))
                {
                    logger.LogWarning("Refused to send {Path}: {Reason}", request.Path, reason);
                    await server.FailFileReadAsync(request.Id, reason, stoppingToken);
                    return;
                }

                FileStream file;
                try
                {
                    file = new FileStream(request.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                        bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    await server.FailFileReadAsync(request.Id, "The file no longer exists on the machine.", stoppingToken);
                    return;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    await server.FailFileReadAsync(request.Id, $"The indexer can't open the file: {ex.Message}", stoppingToken);
                    return;
                }

                await using (file)
                {
                    var length = file.Length;
                    var offset = Math.Clamp(request.Offset, 0, length);
                    file.Position = offset;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    deadline.CancelAfter(MaxUploadTime);
                    await server.SendFileChunkAsync(request.Id, file, Math.Min(request.Length, length - offset), length, deadline.Token);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Usually the person stopped watching or skipped ahead, which ends the upload.
                logger.LogDebug("Sending {Path} stopped: {Error}", request.Path, ex.Message);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _slots.Release();
            }
        }

        private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
