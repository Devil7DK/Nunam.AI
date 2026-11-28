using Nunam.Core.Entities;

namespace Nunam.Core.AI.Safety
{
    /// <param name="Score">The local classifier's nudity probability; <c>null</c> from the vision model.</param>
    public record SafetyVerdict(ImageSafety Safety, SafetySource Source, float? Score);
}
