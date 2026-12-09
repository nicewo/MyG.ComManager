using System.Globalization;
using System.Text;

namespace MyG.ComManager.Core.Modbus;

public enum AsciiDecodeStatus { Incomplete, Ok, LrcError, Invalid }

/// <summary>
/// Modbus ASCII çerçeveleme: ':' + adres/fonksiyon/veri HEX + LRC HEX + CR LF.
/// Uygulamanın geri kalanı RTU çerçevesiyle çalışır; burada RTU (CRC'li) ↔ ASCII dönüşümü yapılır.
/// </summary>
public static class ModbusAscii
{
    /// <summary>LRC: baytların toplamının ikiye tümleyeni.</summary>
    public static byte Lrc(ReadOnlySpan<byte> data)
    {
        byte sum = 0;
        foreach (var b in data) sum += b;
        return unchecked((byte)-sum);
    }

    /// <summary>RTU çerçevesini (son 2 bayt CRC) ASCII çerçeveye çevirir.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> rtuFrame)
    {
        if (rtuFrame.Length < 4) throw new ArgumentException("Çerçeve çok kısa.", nameof(rtuFrame));
        var body = rtuFrame[..^2];
        var sb = new StringBuilder(body.Length * 2 + 5).Append(':');
        foreach (var b in body) sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        sb.Append(Lrc(body).ToString("X2", CultureInfo.InvariantCulture)).Append("\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Gelen baytlarda ilk ':' ile başlayıp LF ile biten çerçeveyi çözer. Başarılıysa <paramref name="rtuFrame"/>
    /// CRC eklenmiş RTU karşılığıdır (RTU ayrıştırıcısı aynen kullanılabilir).
    /// </summary>
    public static AsciiDecodeStatus TryDecode(ReadOnlySpan<byte> rx, out byte[] rtuFrame)
    {
        rtuFrame = [];
        var start = rx.IndexOf((byte)':');
        if (start < 0) return AsciiDecodeStatus.Incomplete;
        var lf = rx[start..].IndexOf((byte)'\n');
        if (lf < 0) return AsciiDecodeStatus.Incomplete;
        var line = rx.Slice(start + 1, lf - 1);
        if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
        if (line.Length < 6 || line.Length % 2 != 0) return AsciiDecodeStatus.Invalid;

        var bytes = new byte[line.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            var hi = HexValue(line[i * 2]);
            var lo = HexValue(line[i * 2 + 1]);
            if (hi < 0 || lo < 0) return AsciiDecodeStatus.Invalid;
            bytes[i] = (byte)((hi << 4) | lo);
        }
        var body = bytes.AsSpan(0, bytes.Length - 1);
        if (Lrc(body) != bytes[^1]) return AsciiDecodeStatus.LrcError;
        rtuFrame = Checksums.Append(body.ToArray(), ChecksumKind.Crc16Modbus);
        return AsciiDecodeStatus.Ok;
    }

    private static int HexValue(byte c) => c switch
    {
        >= (byte)'0' and <= (byte)'9' => c - '0',
        >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
        _ => -1,
    };
}
