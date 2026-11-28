using Nunam.Core.AI;

namespace Nunam.Core.Entities
{
    /// <summary>
    /// How the AI worker rates images it is about to describe; one row. The vision model should run on
    /// your own hardware: rating an image with a cloud model would send it to the cloud first.
    /// </summary>
    public class SafetyCheckSettings : EntityBase
    {
        public SafetyCheckMode Mode { get; set; } = SafetyCheckMode.Local;
        public AIProvider VisionKind { get; set; } = AIProvider.Ollama;
        public string? VisionBaseUrl { get; set; }
        public string? VisionModel { get; set; }
    }
}
