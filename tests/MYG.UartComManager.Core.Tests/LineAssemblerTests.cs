using System.Text;
using MYG.UartComManager.Core;

namespace MYG.UartComManager.Core.Tests;

public class LineAssemblerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0);

    private static string S(LineSegment s) => (s.StartsNewLine ? "+" : "~") + Encoding.ASCII.GetString(s.Data);

    [Fact]
    public void FragmentedLineJoinsIntoOne()
    {
        var a = new LineAssembler();
        var r1 = a.Feed("TEM"u8, T0);
        var r2 = a.Feed("P=25\r\nHU"u8, T0.AddMilliseconds(5));
        var r3 = a.Feed("M=40\n"u8, T0.AddMilliseconds(10));
        Assert.Equal(["+TEM"], r1.Select(S));
        Assert.Equal(["~P=25\r\n", "+HU"], r2.Select(S));
        Assert.Equal(["~M=40\n"], r3.Select(S));
    }

    [Fact]
    public void IdleGapStartsNewLine()
    {
        var a = new LineAssembler { SplitOnNewline = false, IdleGap = TimeSpan.FromMilliseconds(50) };
        Assert.Equal(["+AB"], a.Feed("AB"u8, T0).Select(S));
        Assert.Equal(["~CD"], a.Feed("CD"u8, T0.AddMilliseconds(20)).Select(S));
        Assert.Equal(["+EF"], a.Feed("EF"u8, T0.AddMilliseconds(200)).Select(S));
    }

    [Fact]
    public void MaxLineBytesSplits()
    {
        var a = new LineAssembler { SplitOnNewline = false, MaxLineBytes = 4 };
        Assert.Equal(["+ABCD", "+EFGH", "+IJ"], a.Feed("ABCDEFGHIJ"u8, T0).Select(S));
        Assert.Equal(["~KL", "+M"], a.Feed("KLM"u8, T0).Select(S));
    }

    [Fact]
    public void BreakForcesNewLine()
    {
        var a = new LineAssembler();
        a.Feed("AB"u8, T0);
        a.Break();
        Assert.Equal(["+CD"], a.Feed("CD"u8, T0).Select(S));
    }

    [Fact]
    public void EmptyInputDoesNothing() => Assert.Empty(new LineAssembler().Feed([], T0));
}
