using System.Runtime.InteropServices;

namespace MyG.ComManager.Core.Modbus;

/// <param name="Ascii">true: ASCII çerçeve, false: RTU.</param>
/// <param name="IsException">Fonksiyon kodunun en üst biti 1 (istisna cevabı).</param>
public readonly record struct SniffedFrame(bool Ascii, byte Slave, byte Function, int Length, bool IsException);

/// <summary>
/// Pasif dinleme: hatta başka bir master konuşurken yakalanan ham baytlarda geçerli Modbus çerçeveleri arar.
/// RTU'da CRC'si tutan, ASCII'de LRC'si tutan çerçeveler sayılır. Rastgele gürültünün CRC'yi tutturma ihtimali
/// düşük olsa da sıfır değildir; karar verirken birden fazla çerçeve aranmalıdır.
/// </summary>
public static class ModbusSniffer
{
    private static readonly HashSet<byte> Functions = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x0F, 0x10, 0x17, 0x2B];

    public static List<SniffedFrame> Analyze(ReadOnlySpan<byte> stream)
    {
        var frames = new List<SniffedFrame>();
        FindRtu(stream, frames);
        FindAscii(stream, frames);
        return frames;
    }

    private static void FindRtu(ReadOnlySpan<byte> s, List<SniffedFrame> frames)
    {
        var i = 0;
        while (i + 4 <= s.Length)
        {
            var slave = s[i];
            var fc = s[i + 1];
            var baseFc = (byte)(fc & 0x7F);
            if (slave is < 1 or > 247 || !Functions.Contains(baseFc))
            {
                i++;
                continue;
            }
            var found = 0;
            foreach (var len in CandidateLengths(s, i, fc))
            {
                if (len < 4 || i + len > s.Length) continue;
                if (CrcOk(s.Slice(i, len)))
                {
                    found = len;
                    break;
                }
            }
            if (found > 0)
            {
                frames.Add(new SniffedFrame(false, slave, baseFc, found, (fc & 0x80) != 0));
                i += found;
            }
            else
            {
                i++;
            }
        }
    }

    private static IEnumerable<int> CandidateLengths(ReadOnlySpan<byte> s, int i, byte fc)
    {
        var list = new List<int>(4);
        if ((fc & 0x80) != 0)
        {
            list.Add(5);
            return list;
        }
        // İstek (okuma/tekil yazma) ve tekil/çoklu yazma cevabı: 8 bayt
        list.Add(8);
        // Okuma cevabı: 5 + bayt sayısı
        if (i + 2 < s.Length && fc is 0x01 or 0x02 or 0x03 or 0x04 or 0x17) list.Add(5 + s[i + 2]);
        // Çoklu yazma isteği: 9 + bayt sayısı
        if (i + 6 < s.Length && fc is 0x0F or 0x10) list.Add(9 + s[i + 6]);
        return list;
    }

    private static bool CrcOk(ReadOnlySpan<byte> frame)
    {
        var crc = Checksums.Crc16Modbus(frame[..^2]);
        return frame[^2] == (byte)(crc & 0xFF) && frame[^1] == (byte)(crc >> 8);
    }

    private static void FindAscii(ReadOnlySpan<byte> s, List<SniffedFrame> frames)
    {
        var pos = 0;
        while (pos < s.Length)
        {
            var start = s[pos..].IndexOf((byte)':');
            if (start < 0) return;
            start += pos;
            var lf = s[start..].IndexOf((byte)'\n');
            if (lf < 0) return;
            if (ModbusAscii.TryDecode(s.Slice(start, lf + 1), out var rtu) == AsciiDecodeStatus.Ok && rtu.Length >= 4)
            {
                var fc = rtu[1];
                if (rtu[0] is >= 1 and <= 247 && Functions.Contains((byte)(fc & 0x7F)))
                {
                    frames.Add(new SniffedFrame(true, rtu[0], (byte)(fc & 0x7F), lf + 1, (fc & 0x80) != 0));
                }
            }
            pos = start + lf + 1;
        }
    }

    /// <summary>Kısayol: List&lt;byte&gt; üzerinde.</summary>
    public static List<SniffedFrame> Analyze(List<byte> stream) => Analyze(CollectionsMarshal.AsSpan(stream));
}
