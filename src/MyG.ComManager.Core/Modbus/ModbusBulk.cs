namespace MyG.ComManager.Core.Modbus;

/// <summary>Bir istekte gönderilecek ardışık adres bloğu.</summary>
public readonly record struct ModbusBlock(ushort Address, ushort Count);

/// <summary>Bir adres + değer (register 0–65535, bitte 0/1).</summary>
public readonly record struct ModbusPoint(ushort Address, ushort Value);

/// <summary>Toplu okuma/yazmayı protokol sınırlarına göre bloklara böler.</summary>
public static class ModbusBulk
{
    /// <summary>[start, start+count) aralığını en fazla <paramref name="maxPerRequest"/> elemanlık bloklara böler.</summary>
    public static List<ModbusBlock> Split(ushort start, int count, int maxPerRequest)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), "Adet en az 1 olmalı.");
        if (maxPerRequest < 1) throw new ArgumentOutOfRangeException(nameof(maxPerRequest));
        if (start + count > 0x10000) throw new ArgumentOutOfRangeException(nameof(count), "Adres + adet 65535'i aşıyor.");
        var blocks = new List<ModbusBlock>();
        var addr = (int)start;
        var left = count;
        while (left > 0)
        {
            var n = Math.Min(left, maxPerRequest);
            blocks.Add(new ModbusBlock((ushort)addr, (ushort)n));
            addr += n;
            left -= n;
        }
        return blocks;
    }

    /// <summary>
    /// Yazılacak noktaları adrese göre sıralar, ardışık olanları gruplar ve her grubu en fazla
    /// <paramref name="maxPerRequest"/> elemanlık parçalara böler. Aynı adres iki kez varsa son değer geçerlidir.
    /// </summary>
    public static List<(ushort Address, ushort[] Values)> Runs(IEnumerable<ModbusPoint> points, int maxPerRequest)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (maxPerRequest < 1) throw new ArgumentOutOfRangeException(nameof(maxPerRequest));
        var map = new SortedDictionary<ushort, ushort>();
        foreach (var p in points) map[p.Address] = p.Value;

        var runs = new List<(ushort, ushort[])>();
        var current = new List<ushort>();
        var runStart = 0;
        var prev = -2;
        foreach (var (addr, value) in map)
        {
            if (addr != prev + 1 || current.Count >= maxPerRequest)
            {
                if (current.Count > 0) runs.Add(((ushort)runStart, [.. current]));
                current.Clear();
                runStart = addr;
            }
            current.Add(value);
            prev = addr;
        }
        if (current.Count > 0) runs.Add(((ushort)runStart, [.. current]));
        return runs;
    }
}
