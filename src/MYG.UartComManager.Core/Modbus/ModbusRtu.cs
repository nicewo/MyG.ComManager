using System.Buffers.Binary;

namespace MYG.UartComManager.Core.Modbus;

public enum ModbusFunction : byte
{
    ReadCoils = 0x01,
    ReadDiscreteInputs = 0x02,
    ReadHoldingRegisters = 0x03,
    ReadInputRegisters = 0x04,
    WriteSingleCoil = 0x05,
    WriteSingleRegister = 0x06,
    WriteMultipleCoils = 0x0F,
    WriteMultipleRegisters = 0x10,
}

public enum ModbusStatus
{
    /// <summary>Çerçeve henüz tamamlanmadı, daha fazla bayt bekleniyor.</summary>
    Incomplete,
    Ok,
    /// <summary>Slave istisna cevabı döndü (fonksiyon | 0x80).</summary>
    Exception,
    CrcError,
    /// <summary>Cevap isteğe uymuyor (farklı slave / fonksiyon / bayt sayısı).</summary>
    Mismatch,
}

/// <param name="Length">Çerçevenin bayt uzunluğu (CRC dahil); Incomplete ise 0.</param>
/// <param name="Data">Okumada veri baytları (bayt sayısından sonrası), yazmada adres+değer/adet yankısı.</param>
public sealed record ModbusResponse(ModbusStatus Status, int Length, byte ExceptionCode, byte[] Data, string? Detail = null)
{
    public static readonly ModbusResponse Pending = new(ModbusStatus.Incomplete, 0, 0, []);
}

/// <summary>Modbus RTU çerçeve kurma ve ayrıştırma (master tarafı). CRC düşük bayt önce eklenir.</summary>
public static class ModbusRtu
{
    public const int MaxReadBits = 2000;
    public const int MaxReadRegisters = 125;
    public const int MaxWriteBits = 1968;
    public const int MaxWriteRegisters = 123;

    public static bool IsBitFunction(ModbusFunction fc) =>
        fc is ModbusFunction.ReadCoils or ModbusFunction.ReadDiscreteInputs or ModbusFunction.WriteSingleCoil or ModbusFunction.WriteMultipleCoils;

    public static bool IsRead(ModbusFunction fc) => (byte)fc <= 0x04;

    public static byte[] ReadRequest(byte slave, ModbusFunction fc, ushort address, ushort quantity)
    {
        if (!IsRead(fc)) throw new ArgumentException("Okuma fonksiyonu değil.", nameof(fc));
        var max = IsBitFunction(fc) ? MaxReadBits : MaxReadRegisters;
        if (quantity < 1 || quantity > max) throw new ArgumentOutOfRangeException(nameof(quantity), $"Adet 1–{max} olmalı.");
        CheckRange(address, quantity);
        return Frame(slave, fc, w => { w.U16(address); w.U16(quantity); });
    }

    public static byte[] WriteSingleCoil(byte slave, ushort address, bool on) =>
        Frame(slave, ModbusFunction.WriteSingleCoil, w => { w.U16(address); w.U16(on ? (ushort)0xFF00 : (ushort)0x0000); });

    public static byte[] WriteSingleRegister(byte slave, ushort address, ushort value) =>
        Frame(slave, ModbusFunction.WriteSingleRegister, w => { w.U16(address); w.U16(value); });

    public static byte[] WriteMultipleCoils(byte slave, ushort address, IReadOnlyList<bool> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 1 || values.Count > MaxWriteBits) throw new ArgumentOutOfRangeException(nameof(values), $"Bit adedi 1–{MaxWriteBits} olmalı.");
        CheckRange(address, values.Count);
        var bytes = new byte[(values.Count + 7) / 8];
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i]) bytes[i / 8] |= (byte)(1 << (i % 8));
        }
        return Frame(slave, ModbusFunction.WriteMultipleCoils, w =>
        {
            w.U16(address);
            w.U16((ushort)values.Count);
            w.Byte((byte)bytes.Length);
            w.Bytes(bytes);
        });
    }

    public static byte[] WriteMultipleRegisters(byte slave, ushort address, IReadOnlyList<ushort> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 1 || values.Count > MaxWriteRegisters) throw new ArgumentOutOfRangeException(nameof(values), $"Register adedi 1–{MaxWriteRegisters} olmalı.");
        CheckRange(address, values.Count);
        return Frame(slave, ModbusFunction.WriteMultipleRegisters, w =>
        {
            w.U16(address);
            w.U16((ushort)values.Count);
            w.Byte((byte)(values.Count * 2));
            foreach (var v in values) w.U16(v);
        });
    }

    private static void CheckRange(ushort address, int count)
    {
        if (address + count > 0x10000) throw new ArgumentOutOfRangeException(nameof(address), "Adres + adet 65535'i aşıyor.");
    }

    /// <summary>
    /// Gelen baytları isteğe göre ayrıştırır. <paramref name="rx"/> cevabın başından itibaren gelen baytlardır.
    /// </summary>
    public static ModbusResponse TryParse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> rx)
    {
        if (request.Length < 4) throw new ArgumentException("Geçersiz istek.", nameof(request));
        var slave = request[0];
        var fc = request[1];
        if (rx.Length < 2) return ModbusResponse.Pending;
        if (rx[0] != slave) return new(ModbusStatus.Mismatch, rx.Length, 0, [], $"Beklenen slave {slave}, gelen {rx[0]}");

        if (rx[1] == (fc | 0x80))
        {
            if (rx.Length < 5) return ModbusResponse.Pending;
            return CrcOk(rx[..5])
                ? new(ModbusStatus.Exception, 5, rx[2], [])
                : new(ModbusStatus.CrcError, 5, 0, []);
        }
        if (rx[1] != fc) return new(ModbusStatus.Mismatch, rx.Length, 0, [], $"Beklenen fonksiyon {fc:X2}, gelen {rx[1]:X2}");

        int length;
        if (IsRead((ModbusFunction)fc))
        {
            if (rx.Length < 3) return ModbusResponse.Pending;
            var qty = BinaryPrimitives.ReadUInt16BigEndian(request[4..]);
            var expectedBytes = IsBitFunction((ModbusFunction)fc) ? (qty + 7) / 8 : qty * 2;
            if (rx[2] != expectedBytes) return new(ModbusStatus.Mismatch, rx.Length, 0, [], $"Beklenen {expectedBytes} veri baytı, cevapta {rx[2]}");
            length = 3 + rx[2] + 2;
        }
        else
        {
            length = 8;
        }
        if (rx.Length < length) return ModbusResponse.Pending;

        var frame = rx[..length];
        if (!CrcOk(frame)) return new(ModbusStatus.CrcError, length, 0, []);
        var data = IsRead((ModbusFunction)fc) ? frame[3..^2].ToArray() : frame[2..^2].ToArray();
        return new(ModbusStatus.Ok, length, 0, data);
    }

    /// <summary>Okuma cevabının toplam uzunluğu (istisna değilse).</summary>
    public static int ExpectedLength(ReadOnlySpan<byte> request)
    {
        var fc = (ModbusFunction)request[1];
        if (!IsRead(fc)) return 8;
        var qty = BinaryPrimitives.ReadUInt16BigEndian(request[4..]);
        return 5 + (IsBitFunction(fc) ? (qty + 7) / 8 : qty * 2);
    }

    public static ushort[] Registers(ReadOnlySpan<byte> data)
    {
        var regs = new ushort[data.Length / 2];
        for (var i = 0; i < regs.Length; i++) regs[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]);
        return regs;
    }

    public static bool[] Bits(ReadOnlySpan<byte> data, int count)
    {
        var bits = new bool[Math.Min(count, data.Length * 8)];
        for (var i = 0; i < bits.Length; i++) bits[i] = (data[i / 8] & (1 << (i % 8))) != 0;
        return bits;
    }

    public static string ExceptionText(byte code) => code switch
    {
        0x01 => "Geçersiz fonksiyon (cihaz bu fonksiyonu desteklemiyor)",
        0x02 => "Geçersiz veri adresi (adres/adet cihazda yok)",
        0x03 => "Geçersiz veri değeri",
        0x04 => "Slave cihaz hatası",
        0x05 => "Onaylandı, işleniyor (ACK)",
        0x06 => "Slave meşgul",
        0x08 => "Bellek parite hatası",
        0x0A => "Ağ geçidi yolu yok",
        0x0B => "Ağ geçidinin arkasındaki cihaz cevap vermedi",
        _ => "Bilinmeyen istisna",
    };

    public static string FunctionLabel(ModbusFunction fc) => fc switch
    {
        ModbusFunction.ReadCoils => "01 Coil oku",
        ModbusFunction.ReadDiscreteInputs => "02 Dijital giriş oku",
        ModbusFunction.ReadHoldingRegisters => "03 Holding register oku",
        ModbusFunction.ReadInputRegisters => "04 Input register oku",
        ModbusFunction.WriteSingleCoil => "05 Tek coil yaz",
        ModbusFunction.WriteSingleRegister => "06 Tek register yaz",
        ModbusFunction.WriteMultipleCoils => "15 Çoklu coil yaz",
        ModbusFunction.WriteMultipleRegisters => "16 Çoklu register yaz",
        _ => ((byte)fc).ToString("X2", System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>Modicon referans numarası (ör. holding 0 → 40001).</summary>
    public static string Reference(ModbusFunction fc, ushort address)
    {
        var prefix = fc switch
        {
            ModbusFunction.ReadCoils or ModbusFunction.WriteSingleCoil or ModbusFunction.WriteMultipleCoils => 0,
            ModbusFunction.ReadDiscreteInputs => 1,
            ModbusFunction.ReadInputRegisters => 3,
            _ => 4,
        };
        var n = address + 1;
        return n <= 9999 ? $"{prefix}{n:D4}" : $"{prefix}{n:D5}";
    }

    private static bool CrcOk(ReadOnlySpan<byte> frame)
    {
        var crc = Checksums.Crc16Modbus(frame[..^2]);
        return frame[^2] == (byte)(crc & 0xFF) && frame[^1] == (byte)(crc >> 8);
    }

    private static byte[] Frame(byte slave, ModbusFunction fc, Action<FrameWriter> body)
    {
        var w = new FrameWriter();
        w.Byte(slave);
        w.Byte((byte)fc);
        body(w);
        return Checksums.Append(w.ToArray(), ChecksumKind.Crc16Modbus);
    }

    private sealed class FrameWriter
    {
        private readonly List<byte> _b = new(16);
        public void Byte(byte v) => _b.Add(v);
        public void Bytes(byte[] v) => _b.AddRange(v);
        public void U16(ushort v) { _b.Add((byte)(v >> 8)); _b.Add((byte)v); }
        public byte[] ToArray() => [.. _b];
    }
}
