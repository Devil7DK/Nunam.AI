namespace Nunam.API.Contracts
{
    /// <param name="Faces">Files the user can see with this person in them.</param>
    /// <param name="CoverFaceId">The clearest of them, for the thumbnail.</param>
    /// <param name="CoverExplicit">The cover comes from an image rated explicit: the person has no other face.</param>
    public record PersonSummary(Guid Id, string? Name, bool Hidden, int Faces, Guid CoverFaceId, bool CoverExplicit = false);

    /// <param name="Name">Empty takes the name away.</param>
    public record PersonUpdate(string? Name, bool? Hidden);

    public record PersonMerge(Guid Into);

    /// <summary>A face in a file's preview: its box as fractions of the preview's size, and who it is.</summary>
    public record FileFace(Guid Id, float X, float Y, float Width, float Height, Guid? PersonId, string? PersonName);

    /// <summary>Puts a face in a person: an existing one by id, one found or created by name, or none at all.</summary>
    public record FaceAssignment(Guid? PersonId, string? Name);

    /// <summary>The People section of the AI page.</summary>
    /// <param name="WorkerError">Why the AI worker can't find faces; <c>null</c> when it can or hasn't said.</param>
    /// <param name="WorkerReportedAt">When the worker last said whether it can; <c>null</c> since the server started.</param>
    /// <param name="Images">Images and videos with a preview to search.</param>
    public record FaceSettingsInfo(bool Enabled, string? WorkerError, DateTimeOffset? WorkerReportedAt,
        int Images, int Scanned, int Faces, int People, int Named, DescribeQueue Queue);

    public record FaceSettingsRequest(bool Enabled);

    /// <param name="Queued">Images queued for faces by this request.</param>
    public record FaceBackfillResult(int Queued);
}
