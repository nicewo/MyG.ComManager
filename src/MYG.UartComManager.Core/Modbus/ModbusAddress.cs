using System.Globalization;
using System.Text.RegularExpressions;

namespace MYG.UartComManager.Core.Modbus;

/// <summary>
/// Adres girişi: "100", "0x1064", ya da Delta DVP cihaz adı ("D100", "M10", "X7", "Y17" — X/Y sekizlik).
/// Delta DVP Modbus adres haritası (DVP-ES/EX/SS/SA/SX/SV/SC/EH):
/// S 0000h, X 0400h, Y 0500h, T 0600h, M 0800h (M0–M1535) / B000h (M1536–M4095), C 0E00h, D 1000h (D0–D4095) / 9000h (D4096–D9999).
/// </summary>
public static partial class ModbusAddress
{
    [GeneratedRegex(@"^\s*([SXYTMCD])\s*(\d+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DeltaName();

    public static bool TryParse(string? text, out ushort address, out string? note)
    {
        address = 0;
        note = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();

        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ushort.TryParse(t.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
        }
        if (t.EndsWith('h') || t.EndsWith('H'))
        {
            return ushort.TryParse(t.AsSpan(0, t.Length - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
        }
        if (ushort.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out address)) return true;

        var m = DeltaName().Match(t);
        if (!m.Success) return false;
        var kind = char.ToUpperInvariant(m.Groups[1].Value[0]);
        var digits = m.Groups[2].Value;
        int? a = kind switch
        {
            'X' or 'Y' => TryOctal(digits) is { } o && o <= 0xFF ? (kind == 'X' ? 0x0400 : 0x0500) + o : null,
            _ => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? kind switch
            {
                'S' when n <= 1023 => 0x0000 + n,
                'T' when n <= 255 => 0x0600 + n,
                'C' when n <= 255 => 0x0E00 + n,
                'M' when n <= 1535 => 0x0800 + n,
                'M' when n <= 4095 => 0xB000 + (n - 1536),
                'D' when n <= 4095 => 0x1000 + n,
                'D' when n <= 9999 => 0x9000 + (n - 4096),
                _ => null,
            } : null,
        };
        if (a is null) return false;
        address = (ushort)a.Value;
        note = $"Delta DVP {kind}{digits} → {address} (0x{address:X4})";
        return true;
    }

    private static int? TryOctal(string digits)
    {
        var v = 0;
        foreach (var c in digits)
        {
            if (c is < '0' or > '7') return null;
            v = v * 8 + (c - '0');
            if (v > 0xFFFF) return null;
        }
        return v;
    }

    /// <summary>Adresin Delta DVP karşılığı (ör. 0x1064 register → "D100"); karşılık yoksa null.</summary>
    public static string? DeltaName(ushort address, bool bit)
    {
        if (bit)
        {
            return address switch
            {
                <= 0x03FF => $"S{address}",
                >= 0x0400 and <= 0x04FF => $"X{Convert.ToString(address - 0x0400, 8)}",
                >= 0x0500 and <= 0x05FF => $"Y{Convert.ToString(address - 0x0500, 8)}",
                >= 0x0600 and <= 0x06FF => $"T{address - 0x0600}",
                >= 0x0800 and <= 0x0DFF => $"M{address - 0x0800}",
                >= 0x0E00 and <= 0x0EFF => $"C{address - 0x0E00}",
                >= 0xB000 and <= 0xB9FF => $"M{address - 0xB000 + 1536}",
                _ => null,
            };
        }
        return address switch
        {
            >= 0x0600 and <= 0x06FF => $"T{address - 0x0600}",
            >= 0x0E00 and <= 0x0EFF => $"C{address - 0x0E00}",
            >= 0x1000 and <= 0x1FFF => $"D{address - 0x1000}",
            >= 0x9000 and <= 0xA70F => $"D{address - 0x9000 + 4096}",
            _ => null,
        };
    }
}
