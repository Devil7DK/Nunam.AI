using System.Text;
using Prometheus;

namespace Nunam.API.Metrics
{
    internal static class MetricLabels
    {
        /// <summary><c>ImageEmbed</c> → <c>image_embed</c>.</summary>
        public static string Of<T>(T value) where T : struct, Enum
        {
            var name = value.ToString();
            var label = new StringBuilder(name.Length + 4);
            foreach (var c in name)
            {
                if (char.IsUpper(c) && label.Length > 0) label.Append('_');
                label.Append(char.ToLowerInvariant(c));
            }
            return label.ToString();
        }

        /// <summary>Sets each series and drops the ones no longer reported, such as a removed machine's.</summary>
        public static void Replace(Gauge gauge, IEnumerable<(string[] Labels, double Value)> series)
        {
            var current = new HashSet<string>();
            foreach (var (labels, value) in series)
            {
                gauge.WithLabels(labels).Set(value);
                current.Add(string.Join('\u001f', labels));
            }
            foreach (var labels in gauge.GetAllLabelValues().ToList())
            {
                if (!current.Contains(string.Join('\u001f', labels))) gauge.RemoveLabelled(labels);
            }
        }
    }
}
