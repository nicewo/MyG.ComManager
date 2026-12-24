using System.Globalization;
using System.Text.Json.Serialization;

namespace MyG.ComManager.Core.Modbus;

/// <summary>Şablon satırının okunacağı Modbus tablosu.</summary>
public enum TemplateKind { Coil, DiscreteInput, HoldingRegister, InputRegister }

/// <summary>Şablondaki bir değer: ad, tür, adres, biçim, çarpan, birim.</summary>
public sealed class TemplateRow
{
    public string Name { get; set; } = "";
    public TemplateKind Kind { get; set; } = TemplateKind.HoldingRegister;

    /// <summary>Yazıldığı gibi saklanır: "100", "0x1064", "D100"… (<see cref="ModbusAddress"/>).</summary>
    public string Address { get; set; } = "";

    public ValueFormat Format { get; set; } = ValueFormat.UInt16;
    public double Multiplier { get; set; } = 1;
    public string Unit { get; set; } = "";

    /// <summary>Canlı trend grafiğinde izlensin mi (isteğe bağlı alan; eski dosyalarda yok = false).</summary>
    public bool Chart { get; set; }

    public TemplateRow Clone() => (TemplateRow)MemberwiseClone();
}

/// <summary>Kaydedilebilir cihaz şablonu (JSON). Yeni alanlar isteğe bağlıdır.</summary>
public sealed class DeviceTemplate
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public List<TemplateRow> Rows { get; set; } = [];

    /// <summary>Diskteki dosya (kaydedilince store doldurur; JSON'a yazılmaz).</summary>
    [JsonIgnore]
    public string? FilePath { get; set; }

    public DeviceTemplate Clone() => new()
    {
        Version = Version,
        Name = Name,
        Note = Note,
        Rows = Rows.Select(r => r.Clone()).ToList(),
    };
}

/// <summary>Bir okuma bloğundaki satır: şablon satır dizini, blok başına göre register/bit ofseti, kaplanan eleman sayısı.</summary>
public readonly record struct TemplateItem(int RowIndex, int Offset, int Words);

/// <summary>Tek istekte okunacak ardışık blok (aynı tür).</summary>
public sealed record TemplateBlock(TemplateKind Kind, ushort Address, ushort Count, IReadOnlyList<TemplateItem> Items);

/// <summary>Okuma planı: bloklar + okunamayacak (geçersiz) satırların hata metni.</summary>
public sealed record TemplatePlan(IReadOnlyList<TemplateBlock> Blocks, IReadOnlyDictionary<int, string> Errors);

/// <summary>Satırın değeri: gösterim (çarpan + birim) ve ham metin.</summary>
public readonly record struct TemplateValue(string Display, string Raw);

public static class DeviceTemplateLogic
{
    public static bool IsBit(TemplateKind k) => k is TemplateKind.Coil or TemplateKind.DiscreteInput;

    public static ModbusFunction ReadFunction(TemplateKind k) => k switch
    {
        TemplateKind.Coil => ModbusFunction.ReadCoils,
        TemplateKind.DiscreteInput => ModbusFunction.ReadDiscreteInputs,
        TemplateKind.InputRegister => ModbusFunction.ReadInputRegisters,
        _ => ModbusFunction.ReadHoldingRegisters,
    };

    public static string Label(TemplateKind k) => k switch
    {
        TemplateKind.Coil => "Coil",
        TemplateKind.DiscreteInput => "Giriş",
        TemplateKind.InputRegister => "Input",
        _ => "Holding",
    };

    /// <summary>Satırın kapladığı bit/register sayısı (32 bit biçimler 2 register).</summary>
    public static int WordCount(TemplateRow row) => IsBit(row.Kind) || !RegisterFormat.Is32Bit(row.Format) ? 1 : 2;

    /// <summary>Satırı doğrular; hata varsa metnini verir.</summary>
    public static string? Validate(TemplateRow row)
    {
        if (!ModbusAddress.TryParse(row.Address, out var a, out _)) return $"Geçersiz adres: '{row.Address}'";
        if (a + WordCount(row) > 0x10000) return "Adres + boyut 65535'i aşıyor";
        if (!double.IsFinite(row.Multiplier)) return "Geçersiz çarpan";
        return null;
    }

    /// <summary>
    /// Satırları türe göre gruplar; adrese göre sıralayıp bitişik (ya da çakışan) adresleri tek bloğa birleştirir.
    /// Aralarda boşluk olan adresler ayrı istek olur (okunmamış adres istenmez). Geçersiz satırlar <see cref="TemplatePlan.Errors"/>'a girer.
    /// </summary>
    public static TemplatePlan Plan(IReadOnlyList<TemplateRow> rows, int maxRegisters = ModbusRtu.MaxReadRegisters, int maxBits = ModbusRtu.MaxReadBits)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var errors = new Dictionary<int, string>();
        var entries = new List<(int Index, TemplateKind Kind, int Addr, int Words)>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (Validate(rows[i]) is { } err)
            {
                errors[i] = err;
                continue;
            }
            ModbusAddress.TryParse(rows[i].Address, out var a, out _);
            entries.Add((i, rows[i].Kind, a, WordCount(rows[i])));
        }

        var blocks = new List<TemplateBlock>();
        foreach (var group in entries.GroupBy(e => e.Kind).OrderBy(g => g.Key))
        {
            var max = IsBit(group.Key) ? maxBits : maxRegisters;
            var items = new List<(int Index, int Addr, int Words)>();
            var start = 0;
            var end = 0;

            void Flush()
            {
                if (items.Count == 0) return;
                blocks.Add(new TemplateBlock(group.Key, (ushort)start, (ushort)(end - start),
                    items.Select(x => new TemplateItem(x.Index, x.Addr - start, x.Words)).ToList()));
                items.Clear();
            }

            foreach (var e in group.OrderBy(x => x.Addr).ThenBy(x => x.Index))
            {
                var eEnd = e.Addr + e.Words;
                if (items.Count > 0 && e.Addr <= end && Math.Max(end, eEnd) - start <= max)
                {
                    end = Math.Max(end, eEnd);
                }
                else
                {
                    Flush();
                    start = e.Addr;
                    end = eEnd;
                }
                items.Add((e.Index, e.Addr, e.Words));
            }
            Flush();
        }
        return new TemplatePlan(blocks, errors);
    }

    /// <summary>
    /// Satırın değerini okunan word'lerden (bitte 0/1) üretir. Sayısal biçimlerde çarpan uygulanır, birim eklenir;
    /// HEX/Binary biçimlerde ve bitlerde çarpan uygulanmaz.
    /// </summary>
    public static TemplateValue Evaluate(TemplateRow row, IReadOnlyList<ushort> words, bool wordSwap)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(words);
        var need = WordCount(row);
        if (words.Count < need) return new TemplateValue("(eksik veri)", "");
        var unit = string.IsNullOrWhiteSpace(row.Unit) ? "" : " " + row.Unit.Trim();

        if (IsBit(row.Kind))
        {
            var on = words[0] != 0;
            return new TemplateValue((on ? "1" : "0") + unit, on ? "1" : "0");
        }

        var raw = need == 2
            ? words[0].ToString("X4", CultureInfo.InvariantCulture) + " " + words[1].ToString("X4", CultureInfo.InvariantCulture)
            : words[0].ToString("X4", CultureInfo.InvariantCulture);
        var plain = RegisterFormat.Format([.. words.Take(need)], row.Format, wordSwap)[0];

        if (row.Format is ValueFormat.Hex or ValueFormat.Binary) return new TemplateValue(plain + unit, raw);
        if (row.Multiplier == 1) return new TemplateValue(plain + unit, raw);

        if (!double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return new TemplateValue(plain + unit, raw); // NaN/∞ gibi sayıya çevrilemeyenler
        var scaled = number * row.Multiplier;
        return new TemplateValue(scaled.ToString("G10", CultureInfo.InvariantCulture) + unit, raw);
    }

    /// <summary>
    /// Trend için sayısal değer: bit 0/1; sayısal biçimlerde ham × çarpan; HEX/Binary'de işaretsiz tam sayı.
    /// Sayıya çevrilemeyen (NaN, eksik veri) için false.
    /// </summary>
    public static bool TryGetNumber(TemplateRow row, IReadOnlyList<ushort> words, bool wordSwap, out double value)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(words);
        value = double.NaN;
        var need = WordCount(row);
        if (words.Count < need) return false;
        if (IsBit(row.Kind))
        {
            value = words[0] != 0 ? 1 : 0;
            return true;
        }
        if (row.Format is ValueFormat.Hex or ValueFormat.Binary)
        {
            if (need == 1) value = words[0];
            else value = wordSwap ? ((uint)words[1] << 16 | words[0]) : ((uint)words[0] << 16 | words[1]);
            return true;
        }
        var plain = RegisterFormat.Format([.. words.Take(need)], row.Format, wordSwap)[0];
        if (!double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n)) return false;
        value = n * row.Multiplier;
        return double.IsFinite(value);
    }

    /// <summary>Çarpan girişi: nokta ya da virgül ondalık. Boş = 1.</summary>
    public static bool TryParseMultiplier(string? text, out double value)
    {
        value = 1;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var t = text.Trim().Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}
