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

        /// <summary>
        /// Holds InsightFace's <c>det_10g.onnx</c> and <c>w600k_r50.onnx</c> (from buffalo_l); relative to the
        /// program's folder. Their licence keeps them out of the image, so faces are found only once they're here.
        /// </summary>
        public string FaceModelFolder { get; set; } = "models/faces";

        /// <summary>Faces jobs claimed per poll and analysed side by side, on the CPU.</summary>
        public int FaceConcurrency { get; set; } = 2;

        /// <summary>Detections the face detector is less sure of are dropped, 0 to 1.</summary>
        public float FaceMinScore { get; set; } = 0.7f;

        /// <summary>Faces narrower than this many pixels in the preview are dropped: too small to tell people apart.</summary>
        public int FaceMinPixels { get; set; } = 40;

        /// <summary>Holds SigLIP's vision model for image search; relative to the worker's folder. The image ships it.</summary>
        public string ImageModelFolder { get; set; } = "models";

        /// <summary>ImageEmbed jobs claimed per poll and read in one run of the model.</summary>
        public int ImageEmbedBatchSize { get; set; } = 8;

        /// <summary>CPU threads the model may use; 0 for all.</summary>
        public int ImageEmbedThreads { get; set; } = 0;

        /// <summary>Claims per job before a job that keeps stopping the worker is failed.</summary>
        public int MaxAttempts { get; set; } = 3;
    }
}
