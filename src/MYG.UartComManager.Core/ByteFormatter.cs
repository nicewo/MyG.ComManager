using System.Text;

namespace MYG.UartComManager.Core;

public static class ByteFormatter
{
    public static string ToHex(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return "";
        }
        var sb = new StringBuilder(data.Length * 3);
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }
            sb.Append(data[i].ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Ekranda gösterilecek metin. Satır sonundaki CR/LF atılır; diğer kontrol karakterleri
    /// ⟨0D⟩ biçiminde görünür (sekme hariç). <paramref name="showControl"/> açıksa CR/LF de gösterilir.
    /// </summary>
    public static string ToDisplayText(ReadOnlySpan<byte> data, Encoding encoding, bool showControl)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (!showControl)
        {
            var end = data.Length;
            while (end > 0 && data[end - 1] is 0x0A or 0x0D)
            {
                end--;
            }
            data = data[..end];
        }
        var text = encoding.GetString(data);
        StringBuilder? sb = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var isControl = c < 0x20 && c != '\t' || c == 0x7F;
            if (!isControl)
            {
                sb?.Append(c);
                continue;
            }
            sb ??= new StringBuilder(text, 0, i, text.Length + 16);
            sb.Append('⟨').Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture)).Append('⟩');
        }
        return sb?.ToString() ?? text;
    }
}
