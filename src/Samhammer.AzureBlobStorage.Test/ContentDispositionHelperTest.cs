using FluentAssertions;
using Samhammer.AzureBlobStorage.Services;
using Xunit;

namespace Samhammer.AzureBlobStorage.Test
{
    public class ContentDispositionHelperTest
    {
        [Theory]
        [InlineData("export.xlsx", "export.xlsx", "export.xlsx")]
        [InlineData("Export_2026-12.v2.xlsx", "Export_2026-12.v2.xlsx", "Export_2026-12.v2.xlsx")]
        public void CreateAttachment_SimpleAsciiName_IsUnchanged(string fileName, string expectedFallback, string expectedEncoded)
        {
            var result = ContentDispositionHelper.CreateAttachment(fileName);

            result.Should().Be($"attachment; filename=\"{expectedFallback}\"; filename*=UTF-8''{expectedEncoded}");
        }

        [Theory]
        [InlineData("my export.xlsx", "my export.xlsx", "my%20export.xlsx")] // space stays in the fallback, is encoded in filename*
        [InlineData("Übersicht 5€.xlsx", "_bersicht 5_.xlsx", "%C3%9Cbersicht%205%E2%82%AC.xlsx")] // non-ASCII
        [InlineData("😀.txt", "_.txt", "%F0%9F%98%80.txt")] // surrogate pair becomes one replacement character
        [InlineData("a\"b\\c.txt", "a_b_c.txt", "a%22b%5Cc.txt")] // quote and backslash would break the quoted fallback
        [InlineData("evil\r\nx.txt", "evilx.txt", "evilx.txt")] // control characters (header injection) are removed
        [InlineData("a;b=c.txt", "a;b=c.txt", "a%3Bb%3Dc.txt")] // header delimiters are encoded in filename*
        public void CreateAttachment_SpecialCharacters_AreReplacedOrEncoded(string fileName, string expectedFallback, string expectedEncoded)
        {
            var result = ContentDispositionHelper.CreateAttachment(fileName);

            result.Should().Be($"attachment; filename=\"{expectedFallback}\"; filename*=UTF-8''{expectedEncoded}");
        }
    }
}
