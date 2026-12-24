using System.Globalization;
using System.Text;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Core.Tests;

public class TrendTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 1, 1, 10, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mygcm-trend-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // ---------- Seri / bellek sınırı ----------

    [Fact]
    public void Series_DropsOldestWhenFull()
    {
        var s = new TrendSeries("a", "", 0, capacity: 5);
        for (var i = 0; i < 8; i++) s.Add(T0.AddSeconds(i), i);
        Assert.Equal(5, s.Count);
        var all = s.Snapshot();
        Assert.Equal([3d, 4, 5, 6, 7], all.Select(x => x.Value));
        Assert.Equal(7, s.Last!.Value.Value);
    }

    [Fact]
    public void Series_DefaultCapacityIs20000()
    {
        var s = new TrendSeries("a", "", 0);
        for (var i = 0; i < 20_050; i++) s.Add(T0.AddMilliseconds(i), i);
        Assert.Equal(20_000, s.Count);
        Assert.Equal(50, s.Snapshot()[0].Value);
    }

    [Fact]
    public void Series_GapIsNaN_AndNotCarriedOver()
    {
        var s = new TrendSeries("a", "", 0);
        s.Add(T0, 5);
        s.AddGap(T0.AddSeconds(1));
        Assert.True(s.Last!.Value.IsGap);
        Assert.True(s.Snapshot()[1].IsGap);
        s.Add(T0.AddSeconds(2), double.PositiveInfinity); // sonsuz da boşluk sayılır
        Assert.True(s.Last!.Value.IsGap);
    }

    [Fact]
    public void Series_Window_IncludesOneSampleBeforeStart()
    {
        var s = new TrendSeries("a", "", 0);
        for (var i = 0; i < 10; i++) s.Add(T0.AddSeconds(i), i);
        var w = s.Window(T0.AddSeconds(4.5), T0.AddSeconds(7));
        Assert.Equal([4d, 5, 6, 7], w.Select(x => x.Value));
        Assert.Empty(new TrendSeries("b", "", 1).Window(T0, T0.AddSeconds(1)));
    }

    [Fact]
    public void Series_Nearest_PicksClosest()
    {
        var s = new TrendSeries("a", "", 0);
        Assert.Null(s.Nearest(T0));
        s.Add(T0, 1);
        s.Add(T0.AddSeconds(10), 2);
        Assert.Equal(1, s.Nearest(T0.AddSeconds(3))!.Value.Value);
        Assert.Equal(2, s.Nearest(T0.AddSeconds(7))!.Value.Value);
        Assert.Equal(2, s.Nearest(T0.AddSeconds(100))!.Value.Value);
        Assert.Equal(1, s.Nearest(T0.AddSeconds(-100))!.Value.Value);
    }

    [Fact]
    public void Series_OutOfOrderTimeIsClamped()
    {
        var s = new TrendSeries("a", "", 0);
        s.Add(T0.AddSeconds(5), 1);
        s.Add(T0, 2);
        Assert.Equal(T0.AddSeconds(5), s.Snapshot()[1].Time);
    }

    // ---------- Store ----------

    [Fact]
    public void Store_LimitsToSixSeries_AndReusesSlots()
    {
        var store = new TrendStore();
        var list = new List<TrendSeries>();
        for (var i = 0; i < 6; i++) list.Add(store.TryAdd("s" + i, "")!);
        Assert.True(store.IsFull);
        Assert.Null(store.TryAdd("fazla", ""));
        Assert.Equal([0, 1, 2, 3, 4, 5], list.Select(s => s.Slot));

        store.Remove(list[2]);
        var again = store.TryAdd("yeni", "");
        Assert.NotNull(again);
        Assert.Equal(2, again!.Slot);
    }

    // ---------- Ölçek ----------

    [Fact]
    public void Scale_NoData_Default()
    {
        var a = TrendScale.Compute([double.NaN]);
        Assert.Equal(0, a.Min);
        Assert.Equal(1, a.Max);
    }

    [Fact]
    public void Scale_FlatLine_GetsPadding()
    {
        var a = TrendScale.Compute([5, 5, 5]);
        Assert.True(a.Min < 5 && a.Max > 5);
    }

    [Fact]
    public void Scale_CoversDataWithNiceSteps()
    {
        var a = TrendScale.Compute([12.3, 87.9, double.NaN]);
        Assert.True(a.Min <= 12.3 && a.Max >= 87.9);
        Assert.Equal(20, a.Step);
        Assert.Equal(0, a.Min);
        Assert.Equal(100, a.Max);
        Assert.Equal([0d, 20, 40, 60, 80, 100], a.Ticks());
    }

    [Theory]
    [InlineData(0.13, 0.2)]
    [InlineData(1.0, 1)]
    [InlineData(3.2, 5)]
    [InlineData(7, 10)]
    [InlineData(230, 500)]
    public void NiceNumber_RoundsUp(double raw, double expected)
        => Assert.Equal(expected, TrendScale.NiceNumber(raw), 9);

    [Fact]
    public void Scale_NegativeValues()
    {
        var a = TrendScale.Compute([-40, 10]);
        Assert.True(a.Min <= -40 && a.Max >= 10);
        Assert.Contains(0d, a.Ticks().Select(t => t + 0.0)); // 0 çizgisi var
    }

    // ---------- CSV ----------

    [Fact]
    public void Csv_HeaderRowsGapsAndCulture()
    {
        var a = new TrendSeries("Sıcaklık", "°C", 0);
        var b = new TrendSeries("Ad;lı", "", 1);
        a.Add(T0, 1.5);
        b.Add(T0, 7);
        a.AddGap(T0.AddSeconds(1));
        b.Add(T0.AddSeconds(1), 8);
        a.Add(T0.AddSeconds(2), 2.25);

        var csv = TrendCsv.Build([a, b]);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Zaman;Sıcaklık (°C);\"Ad;lı\"", lines[0]);
        Assert.Equal("2026-01-01 10:00:00.000;1,5;7", lines[1]);
        Assert.Equal("2026-01-01 10:00:01.000;;8", lines[2]); // okunamayan hücre boş
        Assert.Equal("2026-01-01 10:00:02.000;2,25;", lines[3]); // örneği olmayan hücre boş
        Assert.Equal(4, lines.Length);
    }

    [Fact]
    public void Csv_InvariantCultureUsesDot()
    {
        var a = new TrendSeries("x", "", 0);
        a.Add(T0, 1.5);
        Assert.Contains(";1.5", TrendCsv.Build([a], CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Csv_Save_WritesUtf8Bom()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "t.csv");
        var a = new TrendSeries("Isı", "", 0);
        a.Add(T0, 1);
        TrendCsv.Save(path, [a]);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.StartsWith("Zaman;Isı", new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3));
    }

    // ---------- Şablon satırından sayı ----------

    [Fact]
    public void TryGetNumber_AppliesMultiplier()
    {
        var row = new TemplateRow { Address = "0", Format = ValueFormat.UInt16, Multiplier = 0.1 };
        Assert.True(DeviceTemplateLogic.TryGetNumber(row, [253], false, out var v));
        Assert.Equal(25.3, v, 6);
    }

    [Fact]
    public void TryGetNumber_Bit_And_MissingData()
    {
        var bit = new TemplateRow { Address = "0", Kind = TemplateKind.Coil };
        Assert.True(DeviceTemplateLogic.TryGetNumber(bit, [1], false, out var v));
        Assert.Equal(1, v);
        Assert.False(DeviceTemplateLogic.TryGetNumber(bit, [], false, out _));
    }

    [Fact]
    public void TemplateRow_Chart_IsOptionalInJson()
    {
        var store = new DeviceTemplateStore(_dir);
        var t = store.CreateEmpty([]);
        t.Rows.Add(new TemplateRow { Address = "1", Chart = true });
        store.Save(t);
        var loaded = store.LoadAll(out _);
        Assert.True(loaded.Single().Rows.Single().Chart);
        Assert.False(new TemplateRow().Chart);
    }
}
