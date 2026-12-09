using System.Globalization;
using System.Text;

namespace MyG.ComManager.Core.Modbus;

/// <summary>
/// Toplu okunan / içe aktarılan değerler. CSV biçimi (Excel Türkçe ile uyumlu, ';' ayraçlı, UTF-8 BOM'lu):
/// <code>
/// # MyG Com Manager Modbus yedeği
/// # tip=register; slave=2; fonksiyon=03; tarih=2026-12-09 15:20:00
/// Adres;Adres HEX;Delta;Değer;HEX;Int16
/// 4096;0x1000;D0;1234;0x04D2;1234
/// </code>
/// İçe aktarmada yalnız "Adres" ve "Değer" sütunları gerekir; başlık yoksa ilk iki sütun kullanılır.
/// Adres: ondalık, 0x…, …h ya da Delta adı (D100). Değer: ondalık, eksi (Int16), 0x…, 0b….
/// </summary>
public sealed class ModbusSnapshot
{
    public bool IsBits { get; init; }
    public byte? Slave { get; init; }
    public ModbusFunction? Function { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
    public List<ModbusPoint> Points { get; init; } = [];

    public string ToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# MyG Com Manager Modbus yedeği");
        var meta = new List<string> { $"tip={(IsBits ? "bit" : "register")}" };
        if (Slave is { } s) meta.Add($"slave={s}");
        if (Function is { } f) meta.Add($"fonksiyon={(byte)f:D2}");
        meta.Add($"tarih={Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        meta.Add($"adet={Points.Count}");
        sb.Append("# ").AppendLine(string.Join("; ", meta));
        sb.AppendLine(IsBits ? "Adres;Adres HEX;Delta;Değer" : "Adres;Adres HEX;Delta;Değer;HEX;Int16");
        foreach (var p in Points)
        {
            var delta = ModbusAddress.DeltaName(p.Address, IsBits) ?? "";
            sb.Append(p.Address.ToString(CultureInfo.InvariantCulture)).Append(';')
              .Append("0x").Append(p.Address.ToString("X4", CultureInfo.InvariantCulture)).Append(';')
              .Append(delta).Append(';')
              .Append(p.Value.ToString(CultureInfo.InvariantCulture));
            if (!IsBits)
            {
                sb.Append(';').Append("0x").Append(p.Value.ToString("X4", CultureInfo.InvariantCulture))
                  .Append(';').Append(unchecked((short)p.Value).ToString(CultureInfo.InvariantCulture));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static ModbusSnapshot ParseCsv(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var isBits = false;
        byte? slave = null;
        ModbusFunction? function = null;
        int addrCol = 0, valueCol = 1;
        var headerSeen = false;
        var points = new List<ModbusPoint>();
        var lineNo = 0;

        foreach (var rawLine in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            lineNo++;
            var line = rawLine.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                foreach (var kv in line[1..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var parts = kv.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length != 2) continue;
                    switch (parts[0].ToLowerInvariant())
                    {
                        case "tip": isBits = parts[1].Equals("bit", StringComparison.OrdinalIgnoreCase); break;
                        case "slave" when byte.TryParse(parts[1], CultureInfo.InvariantCulture, out var sl): slave = sl; break;
                        case "fonksiyon" when byte.TryParse(parts[1], CultureInfo.InvariantCulture, out var fc): function = (ModbusFunction)fc; break;
                    }
                }
                continue;
            }

            var cells = SplitCells(line);
            if (!headerSeen && cells.Length > 0 && !LooksLikeAddress(cells[0]))
            {
                // Başlık satırı: sütunları adlarına göre bul
                headerSeen = true;
                for (var i = 0; i < cells.Length; i++)
                {
                    var h = cells[i].Trim().ToLowerInvariant();
                    if (h is "adres" or "address" or "adr") addrCol = i;
                    else if (h is "değer" or "deger" or "value" or "ham") valueCol = i;
                }
                continue;
            }
            headerSeen = true;
            if (cells.Length <= Math.Max(addrCol, valueCol))
            {
                throw new FormatException($"Satır {lineNo}: adres ve değer sütunu bulunamadı.");
            }
            if (!ModbusAddress.TryParse(cells[addrCol], out var address, out _))
            {
                throw new FormatException($"Satır {lineNo}: geçersiz adres '{cells[addrCol]}'.");
            }
            points.Add(new ModbusPoint(address, ParseValue(cells[valueCol], isBits, lineNo)));
        }
        if (points.Count == 0) throw new FormatException("Dosyada adres/değer satırı yok.");
        return new ModbusSnapshot { IsBits = isBits, Slave = slave, Function = function, Points = points };
    }

    private static string[] SplitCells(string line)
    {
        var sep = line.Contains(';') ? ';' : line.Contains('\t') ? '\t' : ',';
        return line.Split(sep).Select(c => c.Trim().Trim('"')).ToArray();
    }

    private static bool LooksLikeAddress(string cell) => ModbusAddress.TryParse(cell, out _, out _);

    private static ushort ParseValue(string cell, bool isBits, int lineNo)
    {
        if (isBits)
        {
            var b = RegisterFormat.ParseBits(cell);
            return b.Length == 1 ? (ushort)(b[0] ? 1 : 0) : throw new FormatException($"Satır {lineNo}: bit değeri 0/1 olmalı.");
        }
        var format = cell.StartsWith('-') ? ValueFormat.Int16 : ValueFormat.UInt16;
        try
        {
            var v = RegisterFormat.ParseValues(cell, format, false);
            return v.Length == 1 ? v[0] : throw new FormatException("tek değer olmalı");
        }
        catch (FormatException ex)
        {
            throw new FormatException($"Satır {lineNo}: {ex.Message}");
        }
    }
}
