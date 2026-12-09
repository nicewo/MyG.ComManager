using System.Text;
using MYG.UartComManager.Core;

namespace MYG.UartComManager.Core.Tests;

public class PayloadParserTests
{
    [Theory]
    [InlineData("01 03 00 0A")]
    [InlineData("01-03-00-0a")]
    [InlineData("0x01,0x03,0x00,0x0A")]
    [InlineData("0103000A")]
    [InlineData("  01 03\r\n00 0A ")]
    [InlineData("1 3 0 A")]
    public void ParseHex_AcceptsCommonFormats(string input) =>
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x0A }, PayloadParser.ParseHex(input));

    [Theory]
    [InlineData("0G")]
    [InlineData("123")]
    [InlineData("0x")]
    public void ParseHex_RejectsInvalid(string input) =>
        Assert.Throws<FormatException>(() => PayloadParser.ParseHex(input));

    [Fact]
    public void ParseHex_EmptyGivesEmpty() => Assert.Empty(PayloadParser.ParseHex("   "));

    [Fact]
    public void ParseText_Escapes()
    {
        var bytes = PayloadParser.ParseText(@"\x02AT\r\n\t\\\0\x03", Encoding.ASCII);
        Assert.Equal(new byte[] { 0x02, (byte)'A', (byte)'T', 0x0D, 0x0A, 0x09, (byte)'\\', 0x00, 0x03 }, bytes);
    }

    [Fact]
    public void ParseText_EscapesOffSendsBackslashLiterally() =>
        Assert.Equal(Encoding.ASCII.GetBytes(@"a\r"), PayloadParser.ParseText(@"a\r", Encoding.ASCII, escapes: false));

    [Fact]
    public void ParseText_UnknownEscapeAndTrailingBackslashKept() =>
        Assert.Equal(Encoding.ASCII.GetBytes(@"\q x\"), PayloadParser.ParseText(@"\q x\", Encoding.ASCII));

    [Fact]
    public void ParseText_BadHexEscapeThrows() =>
        Assert.Throws<FormatException>(() => PayloadParser.ParseText(@"\x4", Encoding.ASCII));

    [Fact]
    public void ParseText_TurkishWithWindows1254()
    {
        var enc = TextEncodings.Get("Windows-1254 (Türkçe)");
        Assert.Equal(new byte[] { 0xFE, 0xF0, 0xFD }, PayloadParser.ParseText("şğı", enc));
    }
}
