using System.Globalization;
using System.Text;

namespace MYG.UartComManager.Core;

/// <summary>Gönderilecek veriyi kullanıcı girişinden bayta çevirir.</summary>
public static class PayloadParser
{
    /// <summary>
    /// HEX girişi: "01 03 00 0A", "01-03-00-0A", "0x01,0x03", "0103000A" biçimlerinin hepsi kabul edilir.
    /// Ayraçsız yazımda karakter sayısı çift olmalıdır.
    /// </summary>
    public static byte[] ParseHex(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var result = new List<byte>(input.Length / 2);
        var tokens = input.Split([' ', ',', '-', ':', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in tokens)
        {
            var token = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
            if (token.Length == 0)
            {
                throw new FormatException($"Geçersiz HEX değeri: '{raw}'");
            }
            if (token.Length == 1)
            {
                result.Add(ParseByte(token, raw));
                continue;
            }
            if (token.Length % 2 != 0)
            {
                throw new FormatException($"'{raw}' tek sayıda HEX hanesi içeriyor; baytları boşlukla ayırın ya da başa 0 ekleyin.");
            }
            for (var i = 0; i < token.Length; i += 2)
            {
                result.Add(ParseByte(token.Substring(i, 2), raw));
            }
        }
        return [.. result];
    }

    private static byte ParseByte(string hex, string raw) =>
        byte.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b)
            ? b
            : throw new FormatException($"Geçersiz HEX değeri: '{raw}'");

    /// <summary>
    /// Metin girişi; kaçış dizileri desteklenir: \r \n \t \0 \\ \xHH (ör. "AT\r\n", "\x02DATA\x03").
    /// </summary>
    public static byte[] ParseText(string input, Encoding encoding, bool escapes = true)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(encoding);
        if (!escapes || !input.Contains('\\'))
        {
            return encoding.GetBytes(input);
        }

        var output = new List<byte>(input.Length);
        var text = new StringBuilder();
        void FlushText()
        {
            if (text.Length > 0)
            {
                output.AddRange(encoding.GetBytes(text.ToString()));
                text.Clear();
            }
        }

        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c != '\\' || i == input.Length - 1)
            {
                text.Append(c);
                continue;
            }
            var next = input[++i];
            switch (next)
            {
                case 'r': text.Append('\r'); break;
                case 'n': text.Append('\n'); break;
                case 't': text.Append('\t'); break;
                case '0': text.Append('\0'); break;
                case '\\': text.Append('\\'); break;
                case 'x' or 'X':
                    if (i + 2 < input.Length &&
                        byte.TryParse(input.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b))
                    {
                        FlushText();
                        output.Add(b);
                        i += 2;
                    }
                    else
                    {
                        throw new FormatException($"\\x kaçışından sonra iki HEX hanesi gerekli (konum {i}).");
                    }
                    break;
                default:
                    // Bilinmeyen kaçış: olduğu gibi gönder
                    text.Append('\\').Append(next);
                    break;
            }
        }
        FlushText();
        return [.. output];
    }
}
