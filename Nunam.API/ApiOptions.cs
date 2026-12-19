namespace Nunam.API
{
    public class SearchOptions
    {
        public const string SectionName = "Search";

        /// <summary>
        /// How many top hits each side (keyword, semantic) contributes before they're fused. Pages past
        /// this depth come back empty, so it also caps <c>total</c>. Also used as the HNSW
        /// <c>ef_search</c>, which pgvector caps at 1000.
        /// </summary>
        public int CandidatesPerSide { get; set; } = 200;

        /// <summary>
        /// The embedding backend is on another machine that may be off. Past this, hybrid search
        /// answers from keywords alone rather than hanging.
        /// </summary>
        public int QueryEmbeddingTimeoutSeconds { get; set; } = 10;

        public int MaxLimit { get; set; } = 100;

        /// <summary>A search running longer than this is stopped by the database (503).</summary>
        public int StatementTimeoutSeconds { get; set; } = 15;

        /// <summary>
        /// Semantic hits are kept only within this distance of the best hit's cosine similarity.
        /// Similarity has no absolute meaning across queries (a right answer can score 0.52 for one
        /// query while noise scores 0.59 for another), but within one query the relevant files sit
        /// close to the top and the rest trail off. The spread depends on the embedding model:
        /// 0.05 fits bge-m3, whose scores are compressed; nomic-embed-text needed about 0.08.
        /// </summary>
        public double SemanticRelativeMargin { get; set; } = 0.05;

        /// <summary>How close, in SigLIP cosine similarity, an image must be to a picture searched with.</summary>
        public double PictureMinSimilarity { get; set; } = 0.6;

        /// <summary>
        /// How close an image must be to the words searched for. SigLIP's image–text similarities are small:
        /// fitting photos scored 0.04 to 0.07, and words naming nothing in them stayed below 0.
        /// </summary>
        public double WordsToPictureMinSimilarity { get; set; } = 0.04;
    }
}
