namespace MYG.UartComManager.Core;

public enum LineEnding { None, Cr, Lf, CrLf }

public static class LineEndings
{
    public static byte[] Bytes(LineEnding ending) => ending switch
    {
        LineEnding.Cr => [0x0D],
        LineEnding.Lf => [0x0A],
        LineEnding.CrLf => [0x0D, 0x0A],
        _ => [],
    };

    public static string Label(LineEnding ending) => ending switch
    {
        LineEnding.Cr => "CR",
        LineEnding.Lf => "LF",
        LineEnding.CrLf => "CR+LF",
        _ => "Yok",
    };
}
