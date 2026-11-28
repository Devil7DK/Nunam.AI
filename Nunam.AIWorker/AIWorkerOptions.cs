namespace Nunam.AIWorker
{
    /// <summary>
    /// Tuning for the AI-side queue workers. Batch sizes follow the plan's per-kind strategy
    /// (Describe = one heavy image per call; Embed = many short texts per call).
    /// </summary>
    public class AIWorkerOptions
    {
        public const string SectionName = "AIWorker";

        /// <summary>How often the describe providers are fetched again, picking up changes made in the web UI.</summary>
        public int ProviderRefreshSeconds { get; set; } = 30;

        /// <summary>
        /// Longest wait for one description. A local model on a busy GPU can take minutes; past this
        /// the job is retried.
        /// </summary>
        public int DescribeTimeoutSeconds { get; set; } = 300;

        /// <summary>Embed jobs claimed per poll. Embeddings batch well — many inputs go in a single request.</summary>
        public int EmbedBatchSize { get; set; } = 16;

        /// <summary>Max characters of <c>Content</c> folded into the embedding input (rough token budget).</summary>
        public int ContentCharLimit { get; set; } = 2000;

        /// <summary>Delay between polls when the queue is empty.</summary>
        public int IdlePollSeconds { get; set; } = 5;

        /// <summary>First backoff delay after the AI backend is found unreachable.</summary>
        public int MinBackoffSeconds { get; set; } = 5;

        /// <summary>Backoff ceiling — the GPU machine may be off for a long time; keep retrying patiently.</summary>
        public int MaxBackoffSeconds { get; set; } = 120;

        /// <summary>
        /// A job left in <c>Processing</c> longer than this is assumed abandoned (worker crashed or was
        /// killed) and is returned to the queue. Keep it well above the slowest describe call.
        /// </summary>
        public int StaleJobMinutes { get; set; } = 30;

        /// <summary>
        /// Where the local safety classifier's model is kept, downloaded on first use if missing.
        /// Relative to the program's folder; the image ships it in <c>models</c>.
        /// </summary>
        public string ModelFolder { get; set; } = "models";

        /// <summary>Classify jobs rated at the same time; they share the GPU with describing.</summary>
        public int ClassifyConcurrency { get; set; } = 2;

        /// <summary>Longest wait for the vision model's safety rating before the local classifier answers instead.</summary>
        public int SafetyCheckTimeoutSeconds { get; set; } = 120;

        /// <summary>Claims per job before a job that keeps stopping the worker is failed.</summary>
        public int MaxAttempts { get; set; } = 3;
    }
}
