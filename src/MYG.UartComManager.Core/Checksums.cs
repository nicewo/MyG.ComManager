namespace MYG.UartComManager.Core;

public enum ChecksumKind
{
    None,
    /// <summary>Modbus RTU CRC-16 (poly 0xA001, başlangıç 0xFFFF), düşük bayt önce eklenir.</summary>
    Crc16Modbus,
    /// <summary>Tüm baytların XOR'u (1 bayt).</summary>
    Xor8,
    /// <summary>Tüm baytların toplamı mod 256 (1 bayt).</summary>
    Sum8,
}

public static class Checksums
{
    public static ushort Crc16Modbus(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    public static byte Xor8(ReadOnlySpan<byte> data)
    {
        byte x = 0;
        foreach (var b in data)
        {
            x ^= b;
        }
        return x;
    }

    public static byte Sum8(ReadOnlySpan<byte> data)
    {
        byte s = 0;
        foreach (var b in data)
        {
            s += b;
        }
        return s;
    }

    /// <summary>Seçilen sağlama değerini verinin sonuna ekleyip yeni dizi döner.</summary>
    public static byte[] Append(byte[] data, ChecksumKind kind)
    {
        ArgumentNullException.ThrowIfNull(data);
        return kind switch
        {
            ChecksumKind.Crc16Modbus => AppendCrc(data),
            ChecksumKind.Xor8 => [.. data, Xor8(data)],
            ChecksumKind.Sum8 => [.. data, Sum8(data)],
            _ => data,
        };
    }

    private static byte[] AppendCrc(byte[] data)
    {
        var crc = Crc16Modbus(data);
        return [.. data, (byte)(crc & 0xFF), (byte)(crc >> 8)];
    }
}
