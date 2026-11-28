using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Nunam.Core.Entities;

namespace Nunam.Core.AI.Safety
{
    /// <summary>Asks a vision model whether an image shows nudity, or people or children with skin showing.</summary>
    public sealed partial class VisionSafetyClassifier(AIProvider kind, string baseUrl, string model, TimeSpan timeout) : IDisposable
    {
        public const string Prompt = """
            Rate this image before it is shared with an online service. Answer with one word.
            EXPLICIT: nudity, sexual activity or sexual content, photographed or drawn.
            SENSITIVE: a real person in swimwear or underwear, shirtless, bathing or partly dressed; any child who is not fully dressed; intimate or medical images of a body.
            SAFE: anything else, including fully clothed people, documents, screenshots, places and objects.
            Answer SAFE, SENSITIVE or EXPLICIT.
            """;

        private readonly IChatClient _client = VisionClients.Create(kind, baseUrl, null, model, timeout);

        public string Model => model;

        public async Task<SafetyVerdict> ClassifyAsync(ReadOnlyMemory<byte> image, string mediaType, CancellationToken cancellationToken)
        {
            var message = new ChatMessage(ChatRole.User, [new TextContent(Prompt), new DataContent(image, mediaType)]);
            var response = await _client.GetResponseAsync([message], new ChatOptions
            {
                ModelId = model,
                MaxOutputTokens = 16,
                Temperature = 0,
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None },
            }, cancellationToken);

            var match = Answer().Match(response.Text);
            if (!match.Success)
            {
                throw new InvalidDataException($"{model} gave no rating: \"{Truncate(response.Text)}\".");
            }
            var safety = Enum.Parse<ImageSafety>(match.Value, ignoreCase: true);
            return new SafetyVerdict(safety, SafetySource.Vision, null);
        }

        private static string Truncate(string text) => text.Length > 80 ? text[..80] + "…" : text;

        [GeneratedRegex(@"\b(EXPLICIT|SENSITIVE|SAFE)\b", RegexOptions.IgnoreCase)]
        private static partial Regex Answer();

        public void Dispose() => _client.Dispose();
    }
}
