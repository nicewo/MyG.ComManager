using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using MYG.UartComManager.Core;

namespace MYG.UartComManager.ViewModels;

public enum LineKind { Rx, Tx, Info, Success, Warn, Error }

/// <summary>Tüm satırların ortak görünüm ayarı; değişince satırlar <see cref="TerminalLine.Refresh"/> ile yeniden çizilir.</summary>
public sealed class TerminalFormat
{
    public Encoding Encoding { get; set; } = TextEncodings.Get("UTF-8");
    public bool ShowHex { get; set; }
    public bool ShowControl { get; set; }
}

/// <summary>Terminaldeki bir satır: ham baytlar (RX/TX) ya da program mesajı.</summary>
public sealed class TerminalLine : ObservableObject
{
    private readonly List<byte> _data = [];
    private readonly TerminalFormat _format;
    private readonly string? _message;

    private TerminalLine(DateTime time, LineKind kind, TerminalFormat format, string? message)
    {
        Time = time;
        Kind = kind;
        _format = format;
        _message = message;
    }

    public static TerminalLine Data(DateTime time, LineKind kind, TerminalFormat format, byte[] data)
    {
        var line = new TerminalLine(time, kind, format, null);
        line._data.AddRange(data);
        return line;
    }

    public static TerminalLine Message(DateTime time, LineKind kind, TerminalFormat format, string message) =>
        new(time, kind, format, message);

    public DateTime Time { get; }
    public LineKind Kind { get; }
    public bool IsData => _message is null;
    public int ByteCount => _data.Count;

    public string TimeText => Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    public string Tag => Kind switch
    {
        LineKind.Rx => "RX",
        LineKind.Tx => "TX",
        _ => "··",
    };

    public string Display => _message ?? (_format.ShowHex
        ? ByteFormatter.ToHex(CollectionsMarshal.AsSpan(_data))
        : ByteFormatter.ToDisplayText(CollectionsMarshal.AsSpan(_data), _format.Encoding, _format.ShowControl));

    public void Append(byte[] data)
    {
        _data.AddRange(data);
        OnPropertyChanged(nameof(Display));
    }

    public void Refresh() => OnPropertyChanged(nameof(Display));

    public string ToExport(bool withTime) =>
        (withTime ? Time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " : "") + $"{Tag,-2}  {Display}";
}
