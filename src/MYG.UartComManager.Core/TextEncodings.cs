using System.Text;

namespace MYG.UartComManager.Core;

/// <summary>Seri port metin kodlamaları. Windows-1254 (Türkçe) için kod sayfası sağlayıcısı kaydedilir.</summary>
public static class TextEncodings
{
    static TextEncodings() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static IReadOnlyList<string> Names { get; } = ["UTF-8", "Windows-1254 (Türkçe)", "ASCII", "ISO-8859-9 (Latin-5)", "ISO-8859-1 (Latin-1)"];

    public static Encoding Get(string? name) => name switch
    {
        "Windows-1254 (Türkçe)" => Encoding.GetEncoding(1254),
        "ASCII" => Encoding.ASCII,
        "ISO-8859-9 (Latin-5)" => Encoding.GetEncoding(28599),
        "ISO-8859-1 (Latin-1)" => Encoding.Latin1,
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
    };
}
