using System.Text;

namespace Samhammer.AzureBlobStorage.Services
{
    internal static class ContentDispositionHelper
    {
        private const string Rfc5987AttrChars = "!#$&+-.^_`|~";

        /// <summary>
        /// Creates an attachment Content-Disposition value with an ASCII fallback file name and an RFC 5987 encoded (UTF-8) file name.
        /// </summary>
        /// <param name="fileName">The file name the browser should use.</param>
        /// <returns>The Content-Disposition header value.</returns>
        public static string CreateAttachment(string fileName)
        {
            var sanitized = RemoveControlCharacters(fileName);

            return $"attachment; filename=\"{CreateAsciiFallback(sanitized)}\"; filename*=UTF-8''{EncodeRfc5987(sanitized)}";
        }

        private static string RemoveControlCharacters(string value)
        {
            var builder = new StringBuilder(value.Length);

            foreach (var c in value)
            {
                if (!char.IsControl(c))
                {
                    builder.Append(c);
                }
            }

            return builder.ToString();
        }

        private static string CreateAsciiFallback(string value)
        {
            var builder = new StringBuilder(value.Length);

            foreach (var c in value)
            {
                if (char.IsLowSurrogate(c))
                {
                    // the high surrogate of the pair already produced a replacement character
                    continue;
                }

                var isPrintableAscii = c >= 0x20 && c < 0x7F;
                builder.Append(isPrintableAscii && c != '"' && c != '\\' ? c : '_');
            }

            return builder.ToString();
        }

        private static string EncodeRfc5987(string value)
        {
            var builder = new StringBuilder();

            foreach (var b in Encoding.UTF8.GetBytes(value))
            {
                var c = (char)b;
                var isAttrChar = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || Rfc5987AttrChars.IndexOf(c) >= 0;

                if (isAttrChar)
                {
                    builder.Append(c);
                }
                else
                {
                    builder.Append('%').Append(b.ToString("X2"));
                }
            }

            return builder.ToString();
        }
    }
}
