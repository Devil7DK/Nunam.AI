using Nunam.Core.Entities;

namespace Nunam.API.Contracts
{
    /// <summary>Every stage a file goes through, over the machines the user can see or one of them.</summary>
    public record JobsOverview(IReadOnlyList<JobStage> Stages, IReadOnlyList<JobMachine> Machines, IReadOnlyList<FailedJob> RecentFailures);

    /// <param name="Files">Files this stage applies to.</param>
    /// <param name="Complete">Of those, the ones that have its result.</param>
    /// <param name="PerSecond">Jobs settled per second over the last few minutes.</param>
    /// <param name="Notice">Why the stage isn't running or can't be queued, when it isn't or can't.</param>
    /// <param name="CanManage">Whether the user may queue, retry or clear this stage's jobs.</param>
    public record JobStage(
        IndexJobKind Kind, int Pending, int Processing, int Done, int Failed, double PerSecond,
        int Files, int Complete, string? Notice, bool CanManage);

    /// <param name="CanManage">Whether the user may queue Parse jobs for it: an admin or owner, and it allows remote management.</param>
    public record JobMachine(Guid Id, string Name, bool CanManage);

    public record JobActionRequest(Guid? MachineId);

    /// <param name="Affected">Jobs queued, retried or cleared.</param>
    /// <param name="Skipped">Machines left out because they don't allow remote management.</param>
    public record JobActionResult(int Affected, IReadOnlyList<string> Skipped);
}
