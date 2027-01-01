using System.Security.Cryptography;
using System.Text;

namespace Nunam.Core.Metrics
{
    /// <summary>The Prometheus endpoint, served on a port of its own so only <c>/metrics</c> answers there.</summary>
    public class MetricsOptions
    {
        public const string SectionName = "Metrics";

        /// <summary>The port <c>/metrics</c> answers on; unset turns the endpoint off.</summary>
        public int? Port { get; set; }

        /// <summary>The bearer token a scraper must send. Without one, <c>/metrics</c> stays off even when <see cref="Port"/> is set.</summary>
        public string? Token { get; set; }

        public bool Enabled => Port is not null && !string.IsNullOrWhiteSpace(Token);

        /// <summary>Whether an <c>Authorization</c> header carries <see cref="Token"/>.</summary>
        public bool Accepts(string? authorization)
        {
            const string scheme = "Bearer ";
            if (!Enabled || authorization is null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(authorization[scheme.Length..].Trim()), Encoding.UTF8.GetBytes(Token!));
        }
    }
}
