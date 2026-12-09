namespace MYG.UartComManager.Core;

public static class SerialFormat
{
    public static IReadOnlyList<int> CommonBaudRates { get; } =
        [300, 1200, 2400, 4800, 9600, 14400, 19200, 38400, 57600, 115200, 230400, 250000, 460800, 500000, 921600, 1000000, 2000000];

    /// <summary>"8N1" gibi kısa gösterim. parity: None/Odd/Even/Mark/Space, stopBits: One/OnePointFive/Two.</summary>
    public static string Short(int dataBits, string parity, string stopBits)
    {
        var p = parity switch { "Odd" => "O", "Even" => "E", "Mark" => "M", "Space" => "S", _ => "N" };
        var s = stopBits switch { "Two" => "2", "OnePointFive" => "1.5", _ => "1" };
        return $"{dataBits}{p}{s}";
    }
}
