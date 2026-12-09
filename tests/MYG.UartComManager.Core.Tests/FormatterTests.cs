using System.Text;
using MYG.UartComManager.Core;

namespace MYG.UartComManager.Core.Tests;

public class FormatterTests
{
    [Fact]
    public void ToHex() => Assert.Equal("01 AB FF", ByteFormatter.ToHex([0x01, 0xAB, 0xFF]));

    [Fact]
    public void DisplayText_TrimsLineEndAndMarksControl() =>
        Assert.Equal("⟨02⟩OK\t1⟨03⟩", ByteFormatter.ToDisplayText("\u0002OK\t1\u0003\r\n"u8, Encoding.ASCII, showControl: false));

    [Fact]
    public void DisplayText_ShowControlKeepsCrLf() =>
        Assert.Equal("OK⟨0D⟩⟨0A⟩", ByteFormatter.ToDisplayText("OK\r\n"u8, Encoding.ASCII, showControl: true));

    [Fact]
    public void DisplayText_Utf8Turkish() =>
        Assert.Equal("Sıcaklık: 25°C", ByteFormatter.ToDisplayText(Encoding.UTF8.GetBytes("Sıcaklık: 25°C\n"), TextEncodings.Get("UTF-8"), false));

    [Fact]
    public void SerialFormatShort()
    {
        Assert.Equal("8N1", SerialFormat.Short(8, "None", "One"));
        Assert.Equal("7E2", SerialFormat.Short(7, "Even", "Two"));
    }
}
