using Nunam.Core.Entities;

namespace Nunam.API.Contracts
{
    /// <summary>
    /// One folder's size, as the sum of the indexed files under it. <see cref="Path"/> is null for a
    /// machine, whose entries are its watch folders; <see cref="MachineId"/> is also null for all the
    /// user's machines, whose entries are the machines.
    /// </summary>
    public record DiskUsage(
        Guid? MachineId,
        string? Machine,
        string? Path,
        string? Root,
        string Separator,
        long Bytes,
        int Files,
        IReadOnlyList<UsageEntry> Entries,
        UsageRest? Rest,
        IReadOnlyList<UsageType> Types,
        UsageRest? OtherTypes);

    /// <param name="Name">The name in its folder; for a watch folder, its full path; for a machine, its name.</param>
    /// <param name="FileType">For a folder, the type that takes most of its space.</param>
    /// <param name="FileId">The file, for an entry that is one.</param>
    /// <param name="Entries">A folder's own largest entries, one level down.</param>
    /// <param name="Rest">What a folder holds besides <paramref name="Entries"/>.</param>
    /// <param name="MachineId">Set on machines and their watch folders when every machine is listed.</param>
    public record UsageEntry(
        string Name,
        bool IsFolder,
        long Bytes,
        int Files,
        FileType? FileType,
        Guid? FileId,
        IReadOnlyList<UsageEntry>? Entries,
        UsageRest? Rest,
        Guid? MachineId = null);

    /// <summary>The entries left out of a list, taken together.</summary>
    public record UsageRest(int Items, long Bytes, int Files);

    /// <param name="Extension">Lower case with its dot, or empty for files without one.</param>
    public record UsageType(string Extension, FileType FileType, long Bytes, int Files);
}
