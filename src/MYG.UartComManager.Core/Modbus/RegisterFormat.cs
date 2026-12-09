using System.Globalization;

namespace MYG.UartComManager.Core.Modbus;

public enum ValueFormat { UInt16, Int16, Hex, Binary, UInt32, Int32, Float32 }

/// <summary>Register değerlerini görüntüleme ve yazma girişini çözme. 32 bit tipler iki register kaplar.</summary>
public static class RegisterFormat
{
    public static bool Is32Bit(ValueFormat f) => f is ValueFormat.UInt32 or ValueFormat.Int32 or ValueFormat.Float32;

    public static string Label(ValueFormat f) => f switch
    {
        ValueFormat.UInt16 => "UInt16 (0…65535)",
        ValueFormat.Int16 => "Int16 (±32767)",
        ValueFormat.Hex => "HEX",
        ValueFormat.Binary => "Binary",
        ValueFormat.UInt32 => "UInt32 (2 reg)",
        ValueFormat.Int32 => "Int32 (2 reg)",
        ValueFormat.Float32 => "Float32 (2 reg)",
        _ => f.ToString(),
    };

    /// <summary>
    /// Her register için gösterilecek değer. 32 bit tiplerde değer çiftin ilk satırında, ikinci satır "″" olur.
    /// <paramref name="wordSwap"/>: false = yüksek word önce (AB CD), true = düşük word önce (CD AB — Delta, Siemens bazı cihazlar).
    /// </summary>
    public static string[] Format(IReadOnlyList<ushort> regs, ValueFormat format, bool wordSwap)
    {
        ArgumentNullException.ThrowIfNull(regs);
        var result = new string[regs.Count];
        if (!Is32Bit(format))
        {
            for (var i = 0; i < regs.Count; i++) result[i] = Format16(regs[i], format);
            return result;
        }
        for (var i = 0; i < regs.Count; i += 2)
        {
            if (i + 1 >= regs.Count)
            {
                result[i] = "(çift eksik)";
                break;
            }
            var raw = Combine(regs[i], regs[i + 1], wordSwap);
            result[i] = format switch
            {
                ValueFormat.UInt32 => raw.ToString(CultureInfo.InvariantCulture),
                ValueFormat.Int32 => unchecked((int)raw).ToString(CultureInfo.InvariantCulture),
                _ => FormatFloat(BitConverter.UInt32BitsToSingle(raw)),
            };
            result[i + 1] = "″";
        }
        return result;
    }

    public static string Format16(ushort v, ValueFormat format) => format switch
    {
        ValueFormat.Int16 => unchecked((short)v).ToString(CultureInfo.InvariantCulture),
        ValueFormat.Hex => "0x" + v.ToString("X4", CultureInfo.InvariantCulture),
        ValueFormat.Binary => Convert.ToString(v, 2).PadLeft(16, '0').Insert(12, " ").Insert(8, " ").Insert(4, " "),
        _ => v.ToString(CultureInfo.InvariantCulture),
    };

    private static string FormatFloat(float f) => f.ToString("G7", CultureInfo.InvariantCulture);

    private static uint Combine(ushort first, ushort second, bool wordSwap) =>
        wordSwap ? ((uint)second << 16) | first : ((uint)first << 16) | second;

    /// <summary>
    /// Yazma girişi: virgül/boşlukla ayrılmış değerler. Sayılar seçili formata göre yorumlanır; 0x… her zaman HEX, 0b… binary.
    /// 32 bit tiplerde her değer iki register üretir.
    /// </summary>
    public static ushort[] ParseValues(string text, ValueFormat format, bool wordSwap)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) throw new FormatException("Yazılacak değer yok.");
        var list = new List<ushort>();
        foreach (var t in tokens)
        {
            if (Is32Bit(format))
            {
                uint raw = format switch
                {
                    ValueFormat.Float32 => BitConverter.SingleToUInt32Bits(float.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture)),
                    ValueFormat.Int32 => unchecked((uint)ParseInteger(t, int.MinValue, int.MaxValue, uint.MaxValue)),
                    _ => (uint)ParseInteger(t, 0, uint.MaxValue, uint.MaxValue),
                };
                var hi = (ushort)(raw >> 16);
                var lo = (ushort)raw;
                if (wordSwap) { list.Add(lo); list.Add(hi); } else { list.Add(hi); list.Add(lo); }
            }
            else
            {
                long min = format == ValueFormat.Int16 ? short.MinValue : 0;
                long max = format == ValueFormat.Int16 ? short.MaxValue : ushort.MaxValue;
                if (format == ValueFormat.Hex && !t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(ushort.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var h)
                        ? h : throw new FormatException($"Geçersiz HEX değer: '{t}'"));
                    continue;
                }
                if (format == ValueFormat.Binary && !t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add((ushort)ParseInteger("0b" + t.Replace("_", ""), 0, ushort.MaxValue, ushort.MaxValue));
                    continue;
                }
                list.Add(unchecked((ushort)ParseInteger(t, min, max, ushort.MaxValue)));
            }
        }
        return [.. list];
    }

    /// <summary>Coil girişi: 1/0, on/off, açık/kapalı, true/false.</summary>
    public static bool[] ParseBits(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) throw new FormatException("Yazılacak değer yok.");
        // "1011" gibi bitişik yazım
        if (tokens.Length == 1 && tokens[0].Length > 1 && tokens[0].All(c => c is '0' or '1'))
        {
            return tokens[0].Select(c => c == '1').ToArray();
        }
        return tokens.Select(t => t.ToLowerInvariant() switch
        {
            "1" or "on" or "true" or "açık" or "acik" => true,
            "0" or "off" or "false" or "kapalı" or "kapali" => false,
            _ => throw new FormatException($"Geçersiz bit değeri: '{t}' (1/0, on/off)"),
        }).ToArray();
    }

    private static long ParseInteger(string t, long min, long max, long patternMax)
    {
        long v;
        var neg = t.StartsWith('-');
        var body = neg ? t[1..] : t;
        if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(body.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var h) || h > long.MaxValue)
                throw new FormatException($"Geçersiz HEX değer: '{t}'");
            v = (long)h;
        }
        else if (body.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                v = Convert.ToInt64(body[2..], 2);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
            {
                throw new FormatException($"Geçersiz binary değer: '{t}'");
            }
        }
        else if (!long.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out v))
        {
            throw new FormatException($"Geçersiz sayı: '{t}'");
        }
        if (neg) v = -v;
        // HEX/binary yazımı işaretsiz bit deseni olarak kabul et (ör. Int16 için 0xFFFF = -1)
        if (!neg && (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || body.StartsWith("0b", StringComparison.OrdinalIgnoreCase)))
        {
            if (v > patternMax) throw new FormatException($"'{t}' aralık dışında.");
            return v;
        }
        if (v < min || v > max) throw new FormatException($"'{t}' aralık dışında ({min}…{max}).");
        return v;
    }
}
