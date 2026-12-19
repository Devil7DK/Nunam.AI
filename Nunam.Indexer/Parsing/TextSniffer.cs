using System.Text;

namespace Nunam.Indexer.Parsing
{
    /// <summary>
    /// Tells text files apart from binary ones by their first bytes, for files whose extension says nothing,
    /// such as <c>Dockerfile</c>, <c>Makefile</c> or <c>.gitignore</c>.
    /// </summary>
    public static class TextSniffer
    {
        private const int SampleBytes = 8192;

        public static bool LooksLikeText(string path)
        {
            var buffer = new byte[SampleBytes];
            int read;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
            {
                read = stream.ReadAtLeast(buffer, SampleBytes, throwOnEndOfStream: false);
            }
            return LooksLikeText(buffer.AsSpan(0, read));
        }

        public static bool LooksLikeText(ReadOnlySpan<byte> sample)
        {
            if (sample.IsEmpty || sample.Contains((byte)0)) return false;

            var controls = 0;
            foreach (var b in sample)
            {
                if (b < 0x20 && b is not ((byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0C or 0x1B)) controls++;
            }
            if (controls > sample.Length / 100) return false;

            // Not flushed: the sample may end inside a multi-byte character.
            var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
            try
            {
                decoder.GetCharCount(sample, flush: false);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }
    }
}
