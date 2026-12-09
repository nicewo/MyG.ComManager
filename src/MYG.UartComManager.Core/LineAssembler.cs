namespace MYG.UartComManager.Core;

/// <summary>Bir gelen veri parçasının ekrandaki satırlara nasıl dağıtılacağı.</summary>
/// <param name="StartsNewLine">true: yeni satır aç; false: son açık satırın sonuna ekle.</param>
public readonly record struct LineSegment(bool StartsNewLine, byte[] Data);

/// <summary>
/// Seri porttan parça parça gelen baytları satırlara böler. Kurallar:
/// <list type="bullet">
/// <item>Satır sonu bölme açıksa LF (0x0A) satırı kapatır (LF satırda kalır).</item>
/// <item>Son bayttan bu yana <see cref="IdleGap"/> geçtiyse yeni gelen veri yeni satırda başlar (paket arası boşluk).</item>
/// <item>Satır <see cref="MaxLineBytes"/> bayta ulaşınca kapanır.</item>
/// </list>
/// </summary>
public sealed class LineAssembler
{
    private bool _open;
    private int _length;
    private DateTime _last = DateTime.MinValue;

    public bool SplitOnNewline { get; set; } = true;
    public TimeSpan IdleGap { get; set; } = TimeSpan.FromMilliseconds(100);
    public int MaxLineBytes { get; set; } = 1024;

    /// <summary>Açık satırı kapatır; sonraki veri yeni satırda başlar (ör. araya TX satırı girince).</summary>
    public void Break() => _open = false;

    public void Reset()
    {
        _open = false;
        _length = 0;
        _last = DateTime.MinValue;
    }

    public List<LineSegment> Feed(ReadOnlySpan<byte> data, DateTime time)
    {
        var segments = new List<LineSegment>();
        if (data.IsEmpty)
        {
            return segments;
        }
        if (_open && IdleGap > TimeSpan.Zero && time - _last > IdleGap)
        {
            _open = false;
        }
        _last = time;

        var start = 0;
        var startsNew = !_open;
        if (startsNew)
        {
            _length = 0;
        }
        for (var i = 0; i < data.Length; i++)
        {
            _length++;
            var close = (SplitOnNewline && data[i] == 0x0A) || _length >= MaxLineBytes;
            if (!close)
            {
                continue;
            }
            segments.Add(new LineSegment(startsNew, data[start..(i + 1)].ToArray()));
            start = i + 1;
            startsNew = true;
            _length = 0;
        }
        if (start < data.Length)
        {
            segments.Add(new LineSegment(startsNew, data[start..].ToArray()));
            _open = true;
        }
        else
        {
            _open = false;
        }
        return segments;
    }
}
