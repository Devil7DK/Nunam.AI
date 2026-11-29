using System.Collections.Concurrent;
using System.Threading.Channels;
using Nunam.Core.Agents;

namespace Nunam.API.Services
{
    /// <summary>
    /// Passes file reads from the UI to the indexer of the machine that has the file. The indexer keeps a
    /// request open here (<see cref="TakeAsync"/>) and uploads each part asked for, which is streamed on
    /// to the browser without being held in memory.
    /// </summary>
    public sealed class FileRelay
    {
        public const int ChunkBytes = 8 * 1024 * 1024;
        private const int MaxReadsPerTake = 16;
        private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(25);
        private static readonly TimeSpan PickupTimeout = TimeSpan.FromSeconds(20);

        /// <summary>A serving indexer is back within this after each answer, even when the last one was slow to arrive.</summary>
        private static readonly TimeSpan ServingWindow = TimeSpan.FromSeconds(60);

        private const long NeverSeen = long.MinValue / 2;

        private readonly ConcurrentDictionary<Guid, MachineQueue> _machines = new();
        private readonly ConcurrentDictionary<Guid, PendingRead> _pending = new();

        /// <summary>Whether the machine's indexer is taking file reads.</summary>
        public bool IsServing(Guid machineId) =>
            _machines.TryGetValue(machineId, out var machine)
            && (Volatile.Read(ref machine.Waiting) > 0
                || Environment.TickCount64 - Volatile.Read(ref machine.LastSeen) < ServingWindow.TotalMilliseconds);

        /// <summary>
        /// Asks the indexer for up to <paramref name="length"/> bytes from <paramref name="offset"/>; fewer at
        /// the end of the file. The caller must dispose the chunk, which ends the indexer's upload.
        /// </summary>
        public async Task<FileChunk> ReadAsync(Guid machineId, string path, long offset, int length, CancellationToken cancellationToken)
        {
            if (!IsServing(machineId))
            {
                throw new FileRelayException(StatusCodes.Status503ServiceUnavailable,
                    "The machine is offline, or its settings don't let files be opened from here.");
            }

            var read = new PendingRead(machineId, new FileReadRequest(Guid.NewGuid(), path, offset, length));
            _pending[read.Request.Id] = read;
            try
            {
                Queue(machineId).Reads.Writer.TryWrite(read);
                using var pickup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                pickup.CancelAfter(PickupTimeout);
                try
                {
                    return await read.Answer.Task.WaitAsync(pickup.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new FileRelayException(StatusCodes.Status504GatewayTimeout, "The machine didn't send the file in time.");
                }
            }
            finally
            {
                _pending.TryRemove(read.Request.Id, out _);
                read.Answer.TrySetCanceled(CancellationToken.None);
            }
        }

        /// <summary>The reads waiting for this machine, after waiting a while for one.</summary>
        public async Task<List<FileReadRequest>> TakeAsync(Guid machineId, CancellationToken cancellationToken)
        {
            var machine = Queue(machineId);
            Volatile.Write(ref machine.LastSeen, Environment.TickCount64);
            Interlocked.Increment(ref machine.Waiting);
            var taken = new List<FileReadRequest>();
            try
            {
                using var hold = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                hold.CancelAfter(HoldTime);
                while (taken.Count == 0)
                {
                    try
                    {
                        if (!await machine.Reads.Reader.WaitToReadAsync(hold.Token)) break;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    // A read whose browser gave up is skipped rather than sent.
                    while (taken.Count < MaxReadsPerTake && machine.Reads.Reader.TryRead(out var read))
                    {
                        if (!read.Answer.Task.IsCompleted) taken.Add(read.Request);
                    }
                }
            }
            finally
            {
                // A dropped request means the indexer stopped, so opening its files fails at once from now on.
                Volatile.Write(ref machine.LastSeen, cancellationToken.IsCancellationRequested ? NeverSeen : Environment.TickCount64);
                Interlocked.Decrement(ref machine.Waiting);
            }
            return taken;
        }

        /// <summary>
        /// Hands an upload to the browser waiting for it and completes once it was passed on. False when no
        /// one waits for it any more.
        /// </summary>
        public async Task<bool> DeliverAsync(Guid machineId, Guid readId, long fileLength, long length, Stream body, CancellationToken cancellationToken)
        {
            if (!_pending.TryGetValue(readId, out var read) || read.MachineId != machineId) return false;

            var chunk = new FileChunk(fileLength, length, body);
            if (!read.Answer.TrySetResult(chunk)) return false;
            try
            {
                await chunk.Consumed.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
            return true;
        }

        public bool Fail(Guid machineId, Guid readId, string error)
        {
            if (!_pending.TryGetValue(readId, out var read) || read.MachineId != machineId) return false;
            return read.Answer.TrySetException(new FileRelayException(StatusCodes.Status404NotFound, error));
        }

        private MachineQueue Queue(Guid machineId) => _machines.GetOrAdd(machineId, _ => new MachineQueue());

        private sealed class MachineQueue
        {
            public readonly Channel<PendingRead> Reads = Channel.CreateUnbounded<PendingRead>();
            public int Waiting;
            /// <summary><see cref="Environment.TickCount64"/> of the last take.</summary>
            public long LastSeen = NeverSeen;
        }

        private sealed record PendingRead(Guid MachineId, FileReadRequest Request)
        {
            public TaskCompletionSource<FileChunk> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Part of a file on its way from the indexer; disposing it lets the indexer's upload finish.</summary>
    public sealed class FileChunk(long fileLength, long length, Stream body) : IDisposable
    {
        private readonly TaskCompletionSource _consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long FileLength { get; } = fileLength;
        public long Length { get; } = length;
        public Stream Body { get; } = body;
        internal Task Consumed => _consumed.Task;

        public void Dispose() => _consumed.TrySetResult();
    }

    public sealed class FileRelayException(int statusCode, string message) : Exception(message)
    {
        public int StatusCode { get; } = statusCode;
    }
}
