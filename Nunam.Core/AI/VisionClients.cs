using System.ClientModel;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

namespace Nunam.Core.AI
{
    public static class VisionClients
    {
        public static IChatClient Create(AIProvider kind, string baseUrl, string? apiKey, string model, TimeSpan timeout) => kind switch
        {
            AIProvider.OpenAICompatible => new OpenAIClient(
                // Local OpenAI-compatible servers ignore the key, but the SDK requires one.
                new ApiKeyCredential(string.IsNullOrWhiteSpace(apiKey) ? "not-needed" : apiKey),
                new OpenAIClientOptions { Endpoint = new Uri(baseUrl), NetworkTimeout = timeout })
                .GetChatClient(model).AsIChatClient(),
            _ => new OllamaApiClient(new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = timeout }, model),
        };
    }
}
