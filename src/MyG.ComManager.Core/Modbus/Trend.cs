using System.Globalization;
using System.Text;

namespace MyG.ComManager.Core.Modbus;

/// <summary>Trend örneği. <see cref="Value"/> NaN ise okuma başarısızdır (çizgide boşluk).</summary>
public readonly record struct TrendSample(DateTime Time, double Value)
{
    public bool IsGap => double.IsNaN(Value);
}

/// <summary>Bir serinin bellekteki örnekleri: en çok <see cref="Capacity"/> örnek, dolunca en eskisi atılır.</summary>
public sealed class TrendSeries
{
    public const int DefaultCapacity = 20_000;

    private readonly object _lock = new();
    private readonly TrendSample[] _buf;
    private int _start;
    private int _count;

    public TrendSeries(string name, string unit, int slot, int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Name = name;
        Unit = unit;
        Slot = slot;
        Capacity = capacity;
        _buf = new TrendSample[capacity];
    }

    public string Name { get; set; }
    public string Unit { get; set; }

    /// <summary>Renk sırası (0..5). Arayüz paletteki rengi buradan seçer.</summary>
    public int Slot { get; }

    public int Capacity { get; }

    public int Count
    {
        get { lock (_lock) return _count; }
    }

    /// <summary>Başlıkta gösterilen ad (birim varsa parantezle).</summary>
    public string Title => string.IsNullOrWhiteSpace(Unit) ? Name : $"{Name} ({Unit.Trim()})";

    public void Add(DateTime time, double value)
    {
        if (!double.IsFinite(value)) value = double.NaN;
        lock (_lock)
        {
            if (_count > 0)
            {
                var last = _buf[(_start + _count - 1) % Capacity].Time;
                if (time < last) time = last; // sıra bozulmasın
            }
            if (_count == Capacity)
            {
                _buf[_start] = new TrendSample(time, value);
                _start = (_start + 1) % Capacity;
            }
            else
            {
                _buf[(_start + _count) % Capacity] = new TrendSample(time, value);
                _count++;
            }
        }
    }

    /// <summary>Okuma hatası: eski değer sürdürülmez, çizgide boşluk olur.</summary>
    public void AddGap(DateTime time) => Add(time, double.NaN);

    public void Clear()
    {
        lock (_lock)
        {
            _start = 0;
            _count = 0;
        }
    }

    /// <summary>Son örnek (boşluk dahil); hiç örnek yoksa null.</summary>
    public TrendSample? Last
    {
        get
        {
            lock (_lock) return _count == 0 ? null : _buf[(_start + _count - 1) % Capacity];
        }
    }

    /// <summary>Tüm örnekler, zamana göre sıralı.</summary>
    public TrendSample[] Snapshot()
    {
        lock (_lock)
        {
            var r = new TrendSample[_count];
            for (var i = 0; i < _count; i++) r[i] = _buf[(_start + i) % Capacity];
            return r;
        }
    }

    /// <summary>
    /// [from, to] aralığındaki örnekler; çizginin pencere kenarından başlaması için aralıktan önceki son örnek de dahildir.
    /// </summary>
    public TrendSample[] Window(DateTime from, DateTime to)
    {
        lock (_lock)
        {
            var first = LowerBound(from); // time >= from olan ilk dizin
            var begin = first > 0 ? first - 1 : 0;
            var list = new List<TrendSample>();
            for (var i = begin; i < _count; i++)
            {
                var s = _buf[(_start + i) % Capacity];
                if (s.Time > to) break;
                list.Add(s);
            }
            return [.. list];
        }
    }

    /// <summary>Verilen zamana en yakın örnek; seri boşsa null.</summary>
    public TrendSample? Nearest(DateTime time)
    {
        lock (_lock)
        {
            if (_count == 0) return null;
            var i = LowerBound(time);
            if (i == 0) return _buf[_start];
            if (i == _count) return _buf[(_start + _count - 1) % Capacity];
            var a = _buf[(_start + i - 1) % Capacity];
            var b = _buf[(_start + i) % Capacity];
            return (time - a.Time) <= (b.Time - time) ? a : b;
        }
    }

    // time >= t olan ilk mantıksal dizin (yoksa _count). Kilit altında çağrılır.
    private int LowerBound(DateTime t)
    {
        int lo = 0, hi = _count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_buf[(_start + mid) % Capacity].Time < t) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}

/// <summary>Grafikteki serilerin kümesi: en çok <see cref="MaxSeries"/> seri, renk sırası boşa çıkanlardan verilir.</summary>
public sealed class TrendStore
{
    public const int MaxSeries = 6;

    private readonly List<TrendSeries> _series = [];

    public TrendStore(int capacity = TrendSeries.DefaultCapacity) => Capacity = capacity;

    public int Capacity { get; }
    public IReadOnlyList<TrendSeries> Series => _series;
    public bool IsFull => _series.Count >= MaxSeries;

    /// <summary>Yeni seri ekler; 6 seri doluysa null döner.</summary>
    public TrendSeries? TryAdd(string name, string unit)
    {
        if (IsFull) return null;
        var slot = Enumerable.Range(0, MaxSeries).First(s => _series.All(x => x.Slot != s));
        var series = new TrendSeries(name, unit, slot, Capacity);
        _series.Add(series);
        return series;
    }

    public bool Remove(TrendSeries series) => _series.Remove(series);

    public void Clear() => _series.Clear();

    public void ClearSamples()
    {
        foreach (var s in _series) s.Clear();
    }
}

/// <summary>Dikey eksen: en küçük/en büyük değer ve "güzel" adımla çizgi konumları.</summary>
public sealed record TrendAxis(double Min, double Max, double Step)
{
    public IReadOnlyList<double> Ticks()
    {
        var list = new List<double>();
        if (!(Step > 0)) return list;
        var n = (int)Math.Round((Max - Min) / Step);
        for (var i = 0; i <= n && i <= 1000; i++) list.Add(Math.Round(Min + i * Step, 12));
        return list;
    }
}

public static class TrendScale
{
    /// <summary>Değerlere göre otomatik eksen. NaN/∞ yok sayılır; değer yoksa 0–1, düz çizgide ±pay verilir.</summary>
    public static TrendAxis Compute(IEnumerable<double> values, int targetTicks = 5)
    {
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        foreach (var v in values)
        {
            if (!double.IsFinite(v)) continue;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (min > max) return new TrendAxis(0, 1, 0.2);

        if (min == max)
        {
            var pad = Math.Max(Math.Abs(min) * 0.1, 1);
            min -= pad;
            max += pad;
        }
        else
        {
            var pad = (max - min) * 0.02;
            min -= pad;
            max += pad;
        }

        var step = NiceNumber((max - min) / Math.Max(targetTicks, 1));
        var lo = Math.Floor(min / step) * step;
        var hi = Math.Ceiling(max / step) * step;
        return new TrendAxis(Math.Round(lo, 12), Math.Round(hi, 12), step);
    }

    /// <summary>Aralığı 1, 2, 5 × 10ⁿ adımına yuvarlar.</summary>
    public static double NiceNumber(double raw)
    {
        if (!(raw > 0) || !double.IsFinite(raw)) return 1;
        var exp = Math.Floor(Math.Log10(raw));
        var f = raw / Math.Pow(10, exp);
        var nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10;
        return nice * Math.Pow(10, exp);
    }
}

public static class TrendCsv
{
    public static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>
    /// Zaman damgası + verilen seriler. Ayırıcı ';', ondalık virgül (Türkçe Excel). Her benzersiz zaman bir satır;
    /// o zamanda örneği olmayan ya da okunamayan seri hücresi boş kalır.
    /// </summary>
    public static string Build(IReadOnlyList<TrendSeries> series, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(series);
        culture ??= TurkishCulture;
        var snapshots = series.Select(s => s.Snapshot()).ToArray();

        var sb = new StringBuilder();
        sb.Append("Zaman");
        foreach (var s in series) sb.Append(';').Append(Escape(s.Title));
        sb.Append("\r\n");

        var times = snapshots.SelectMany(a => a.Select(x => x.Time)).Distinct().Order().ToList();
        var index = new int[snapshots.Length];
        foreach (var t in times)
        {
            sb.Append(t.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            for (var i = 0; i < snapshots.Length; i++)
            {
                sb.Append(';');
                var arr = snapshots[i];
                while (index[i] < arr.Length && arr[index[i]].Time < t) index[i]++;
                if (index[i] < arr.Length && arr[index[i]].Time == t)
                {
                    var v = arr[index[i]].Value;
                    if (!double.IsNaN(v)) sb.Append(v.ToString("G10", culture));
                    index[i]++;
                }
            }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>UTF-8 BOM'lu kaydeder (Excel Türkçe karakterleri doğru açsın).</summary>
    public static void Save(string path, IReadOnlyList<TrendSeries> series, CultureInfo? culture = null)
        => File.WriteAllText(path, Build(series, culture), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    private static string Escape(string s)
        => s.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
