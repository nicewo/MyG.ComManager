namespace MyG.ComManager.Core.Modbus;

public enum ScanProtocol { Rtu, Ascii, Mks }

public enum SerialParity { None, Even, Odd }

/// <summary>Denenecek bir hat ayarı.</summary>
public sealed record ScanCombo(ScanProtocol Protocol, int BaudRate, int DataBits, SerialParity Parity, int StopBits)
{
    public string Format => $"{DataBits}{Parity switch { SerialParity.Even => "E", SerialParity.Odd => "O", _ => "N" }}{StopBits}";

    public string ProtocolLabel => Protocol switch
    {
        ScanProtocol.Ascii => "Modbus ASCII",
        ScanProtocol.Mks => "MKS (FA/FB)",
        _ => "Modbus RTU",
    };

    public override string ToString() => $"{BaudRate} {Format} {ProtocolLabel}";

    /// <summary>Bir karakterin bit sayısı (başlangıç + veri + parite + stop).</summary>
    public int BitsPerChar => 1 + DataBits + (Parity == SerialParity.None ? 0 : 1) + StopBits;

    /// <summary>
    /// Bir sorgu için bekleme süresi: istek + cevabın hatta geçme süresi + cihazın düşünme payı.
    /// </summary>
    public TimeSpan ProbeTimeout(int marginMs)
    {
        var chars = Protocol switch
        {
            ScanProtocol.Ascii => 17 + 17,
            ScanProtocol.Mks => 4 + 5,
            _ => 8 + 7,
        };
        var wireMs = chars * BitsPerChar * 1000.0 / BaudRate;
        return TimeSpan.FromMilliseconds(Math.Ceiling(wireMs) + Math.Max(10, marginMs));
    }
}

/// <summary>Otomatik algılamada denenecek kombinasyonların sırası (en olası önce).</summary>
public static class ScanPlan
{
    public static IReadOnlyList<int> DefaultBauds { get; } = [9600, 19200, 38400, 115200, 57600, 4800, 2400];

    /// <summary>Yalnız MKS sürücülerin kullandığı standart dışı hızlar.</summary>
    public static IReadOnlyList<int> MksExtraBauds { get; } = [25000, 256000];

    private static readonly (int Data, SerialParity Parity, int Stop)[] RtuFormats =
        [(8, SerialParity.Even, 1), (8, SerialParity.None, 1), (8, SerialParity.Odd, 1), (8, SerialParity.None, 2)];

    private static readonly (int Data, SerialParity Parity, int Stop)[] AsciiFormats =
        [(7, SerialParity.Even, 1), (7, SerialParity.Odd, 1), (8, SerialParity.None, 1), (8, SerialParity.Even, 1)];

    public static List<ScanCombo> Build(bool rtu, bool ascii, bool mks, IReadOnlyList<int>? bauds = null)
    {
        bauds ??= DefaultBauds;
        var list = new List<ScanCombo>();
        foreach (var baud in bauds)
        {
            if (rtu) list.AddRange(RtuFormats.Select(f => new ScanCombo(ScanProtocol.Rtu, baud, f.Data, f.Parity, f.Stop)));
            if (ascii) list.AddRange(AsciiFormats.Select(f => new ScanCombo(ScanProtocol.Ascii, baud, f.Data, f.Parity, f.Stop)));
            if (mks) list.Add(new ScanCombo(ScanProtocol.Mks, baud, 8, SerialParity.None, 1));
        }
        if (mks)
        {
            list.AddRange(MksExtraBauds.Where(b => !bauds.Contains(b)).Select(b => new ScanCombo(ScanProtocol.Mks, b, 8, SerialParity.None, 1)));
        }
        return list;
    }

    /// <summary>Pasif dinlemede denenecek hat ayarları (protokol fark etmez; RTU ve ASCII aynı yakalamada aranır).</summary>
    public static List<ScanCombo> BuildListen(IReadOnlyList<int>? bauds = null)
    {
        bauds ??= DefaultBauds;
        (int, SerialParity, int)[] formats =
            [(8, SerialParity.Even, 1), (8, SerialParity.None, 1), (8, SerialParity.Odd, 1), (8, SerialParity.None, 2), (7, SerialParity.Even, 1), (7, SerialParity.Odd, 1)];
        return bauds.SelectMany(b => formats.Select(f => new ScanCombo(ScanProtocol.Rtu, b, f.Item1, f.Item2, f.Item3))).ToList();
    }

    /// <summary>Hızlı taramada denenecek adresler: kullanıcının yazdığı önce, sonra 1, 2, 3.</summary>
    public static List<byte> QuickAddresses(byte? preferred, bool mks)
    {
        var list = new List<byte>();
        if (preferred is { } p && p > 0 && (mks || p <= 247)) list.Add(p);
        foreach (byte a in new byte[] { 1, 2, 3 })
        {
            if (!list.Contains(a)) list.Add(a);
        }
        return list;
    }
}
