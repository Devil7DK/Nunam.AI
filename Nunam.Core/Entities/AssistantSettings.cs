using Nunam.Core.AI;

namespace Nunam.Core.Entities
{
    /// <summary>
    /// The chat model the Ask page searches with; one row. Without a row the assistant uses the Ollama
    /// server at <c>AI:BaseUrl</c> with <see cref="DefaultModel"/>. A cloud model receives the names,
    /// folders and snippets of the files its searches find.
    /// </summary>
    public class AssistantSettings : EntityBase
    {
        public const string DefaultModel = "gemma4:12b-it-qat";

        public bool Enabled { get; set; } = true;
        public AIProvider Kind { get; set; } = AIProvider.Ollama;

        /// <summary><c>null</c> for the server's <c>AI:BaseUrl</c>.</summary>
        public string? BaseUrl { get; set; }

        /// <summary>Encrypted with the server's secrets key; never returned to browsers.</summary>
        public string? ApiKeyProtected { get; set; }

        public string Model { get; set; } = DefaultModel;
        public bool DisableReasoning { get; set; } = true;

        /// <summary>Whether the Ask page's model may read the text of the files it finds, to answer from them. Off until an admin allows it.</summary>
        public bool AskReadsFiles { get; set; }

        /// <summary>Whether MCP clients may read the text of files. Off until an admin allows it; they can search either way.</summary>
        public bool McpReadsFiles { get; set; }
    }
}
