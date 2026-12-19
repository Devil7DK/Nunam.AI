namespace Nunam.API.Contracts
{
    /// <summary>A picture held for searching with as <c>like:&lt;Token&gt;</c>.</summary>
    public record PictureToken(string Token);

    /// <param name="Error">Why this server can't read pictures or words for image search; <c>null</c> when it can.</param>
    /// <param name="Images">Images and videos with a preview.</param>
    /// <param name="Embedded">Those ready to be found by a picture or by words.</param>
    public record ImageSearchInfo(string? Error, int Images, int Embedded, DescribeQueue Queue);

    public record ImageSearchBackfillResult(int Queued);
}
