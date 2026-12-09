namespace MyG.ComManager.Core.Modbus;

/// <summary>
/// MKS SERVO42D/57D'nin kendi seri protokolü (Modbus kapalıyken): istek FA adr kod [veri] toplam,
/// cevap FB adr kod [veri] toplam. Toplam = tüm baytların toplamı mod 256.
/// </summary>
public static class MksProtocol
{
    /// <summary>En pin durumunu okur (zararsız sorgu); cevapta 1 bayt veri.</summary>
    public const byte ReadEnStatus = 0x3A;

    public static byte[] Request(byte address, byte command, params byte[] data)
    {
        byte[] body = [0xFA, address, command, .. data];
        return [.. body, Checksums.Sum8(body)];
    }

    /// <summary>
    /// Gelen baytlarda (başta yankı ya da çöp olabilir) FB adr kod + <paramref name="dataLength"/> bayt + doğru toplam arar.
    /// </summary>
    public static bool TryFindResponse(ReadOnlySpan<byte> rx, byte address, byte command, int dataLength, out byte[] data)
    {
        data = [];
        var frameLength = 3 + dataLength + 1;
        for (var i = 0; i + frameLength <= rx.Length; i++)
        {
            if (rx[i] != 0xFB || rx[i + 1] != address || rx[i + 2] != command) continue;
            var frame = rx.Slice(i, frameLength);
            if (Checksums.Sum8(frame[..^1]) != frame[^1]) continue;
            data = frame.Slice(3, dataLength).ToArray();
            return true;
        }
        return false;
    }
}
