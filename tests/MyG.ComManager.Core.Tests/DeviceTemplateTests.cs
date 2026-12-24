using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Core.Tests;

public class DeviceTemplateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mygcm-tpl-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static TemplateRow Row(string addr, TemplateKind kind = TemplateKind.HoldingRegister, ValueFormat fmt = ValueFormat.UInt16,
        double mult = 1, string unit = "") => new() { Name = "r" + addr, Address = addr, Kind = kind, Format = fmt, Multiplier = mult, Unit = unit };

    // ---------- Plan ----------

    [Fact]
    public void Plan_MergesAdjacentAndOverlapping_SplitsOnGap()
    {
        TemplateRow[] rows = [Row("12"), Row("10"), Row("11"), Row("20"), Row("10")];
        var plan = DeviceTemplateLogic.Plan(rows);
        Assert.Empty(plan.Errors);
        Assert.Equal(2, plan.Blocks.Count);
        Assert.Equal((ushort)10, plan.Blocks[0].Address);
        Assert.Equal((ushort)3, plan.Blocks[0].Count);
        Assert.Equal(4, plan.Blocks[0].Items.Count);
        Assert.Equal((ushort)20, plan.Blocks[1].Address);
        Assert.Equal((ushort)1, plan.Blocks[1].Count);
        Assert.Contains(plan.Blocks[0].Items, i => i.RowIndex == 0 && i.Offset == 2);
    }

    [Fact]
    public void Plan_32BitTakesTwoRegisters_AndMergesWithNext()
    {
        var plan = DeviceTemplateLogic.Plan([Row("100", fmt: ValueFormat.Float32), Row("102")]);
        var b = Assert.Single(plan.Blocks);
        Assert.Equal((ushort)100, b.Address);
        Assert.Equal((ushort)3, b.Count);
    }

    [Fact]
    public void Plan_SeparatesKinds_AndDeltaNames()
    {
        var plan = DeviceTemplateLogic.Plan([Row("D100"), Row("0", TemplateKind.Coil), Row("1", TemplateKind.Coil), Row("D101", TemplateKind.InputRegister)]);
        Assert.Equal(3, plan.Blocks.Count);
        var holding = plan.Blocks.Single(b => b.Kind == TemplateKind.HoldingRegister);
        Assert.Equal((ushort)0x1000 + 100, holding.Address);
        var coil = plan.Blocks.Single(b => b.Kind == TemplateKind.Coil);
        Assert.Equal((ushort)2, coil.Count);
    }

    [Fact]
    public void Plan_SplitsAtMaxPerRequest()
    {
        var rows = Enumerable.Range(0, 10).Select(i => Row(i.ToString())).ToList();
        var plan = DeviceTemplateLogic.Plan(rows, maxRegisters: 4);
        Assert.Equal([(ushort)4, (ushort)4, (ushort)2], plan.Blocks.Select(b => b.Count).ToArray());
    }

    [Fact]
    public void Plan_InvalidRowsReportedOthersContinue()
    {
        var plan = DeviceTemplateLogic.Plan([Row("abc"), Row("5"), Row("65535", fmt: ValueFormat.UInt32)]);
        Assert.Equal([0, 2], plan.Errors.Keys.Order().ToArray());
        var b = Assert.Single(plan.Blocks);
        Assert.Equal((ushort)5, b.Address);
    }

    // ---------- Değer ----------

    [Fact]
    public void Evaluate_AppliesMultiplierAndUnit()
    {
        var v = DeviceTemplateLogic.Evaluate(Row("0", mult: 0.1, unit: "°C"), [253], false);
        Assert.Equal("25.3 °C", v.Display);
        Assert.Equal("00FD", v.Raw);
    }

    [Fact]
    public void Evaluate_SignedAndPlain()
    {
        Assert.Equal("-5", DeviceTemplateLogic.Evaluate(Row("0", fmt: ValueFormat.Int16), [0xFFFB], false).Display);
        Assert.Equal("-0.5", DeviceTemplateLogic.Evaluate(Row("0", fmt: ValueFormat.Int16, mult: 0.1), [0xFFFB], false).Display);
    }

    [Fact]
    public void Evaluate_32BitWordSwap()
    {
        var row = Row("0", fmt: ValueFormat.UInt32, mult: 2);
        Assert.Equal("131072", DeviceTemplateLogic.Evaluate(row, [0x0001, 0x0000], false).Display);
        Assert.Equal("2", DeviceTemplateLogic.Evaluate(row, [0x0001, 0x0000], true).Display);
        Assert.Equal("0001 0000", DeviceTemplateLogic.Evaluate(row, [0x0001, 0x0000], true).Raw);
    }

    [Fact]
    public void Evaluate_HexIgnoresMultiplier_BitsShowOneZero()
    {
        Assert.Equal("0x00FF", DeviceTemplateLogic.Evaluate(Row("0", fmt: ValueFormat.Hex, mult: 5), [255], false).Display);
        Assert.Equal("1", DeviceTemplateLogic.Evaluate(Row("0", TemplateKind.Coil, mult: 5), [1], false).Display);
        Assert.Equal("(eksik veri)", DeviceTemplateLogic.Evaluate(Row("0", fmt: ValueFormat.Int32), [1], false).Display);
    }

    [Theory]
    [InlineData("0.1", 0.1)]
    [InlineData("0,01", 0.01)]
    [InlineData("", 1)]
    [InlineData("-2", -2)]
    public void TryParseMultiplier_Accepts(string text, double expected)
    {
        Assert.True(DeviceTemplateLogic.TryParseMultiplier(text, out var v));
        Assert.Equal(expected, v);
    }

    [Fact]
    public void TryParseMultiplier_RejectsGarbage()
    {
        Assert.False(DeviceTemplateLogic.TryParseMultiplier("abc", out _));
        Assert.False(DeviceTemplateLogic.TryParseMultiplier("NaN", out _));
    }

    // ---------- Dosya ----------

    [Fact]
    public void Store_SaveLoadRoundTrip_KeepsTurkishAndFields()
    {
        var store = new DeviceTemplateStore(_dir);
        var t = new DeviceTemplate { Name = "Fırın ölçer", Note = "ışık" };
        t.Rows.Add(new TemplateRow { Name = "Sıcaklık", Kind = TemplateKind.InputRegister, Address = "D100", Format = ValueFormat.Float32, Multiplier = 0.1, Unit = "°C" });
        store.Save(t);

        var loaded = Assert.Single(store.LoadAll(out var errors));
        Assert.Empty(errors);
        Assert.Equal("Fırın ölçer", loaded.Name);
        Assert.Equal("ışık", loaded.Note);
        var r = Assert.Single(loaded.Rows);
        Assert.Equal(TemplateKind.InputRegister, r.Kind);
        Assert.Equal("D100", r.Address);
        Assert.Equal(ValueFormat.Float32, r.Format);
        Assert.Equal(0.1, r.Multiplier);
        Assert.Equal("°C", r.Unit);
        Assert.Contains("\"InputRegister\"", File.ReadAllText(loaded.FilePath!));
    }

    [Fact]
    public void Store_LoadAll_SkipsBrokenFile_ToleratesMissingFields()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "bozuk.json"), "{ not json");
        File.WriteAllText(Path.Combine(_dir, "eski.json"), """{ "name": "Eski", "rows": [ { "name": "a", "address": "5" } ] }""");
        var store = new DeviceTemplateStore(_dir);
        var all = store.LoadAll(out var errors);
        Assert.Single(errors);
        var t = Assert.Single(all);
        Assert.Equal("Eski", t.Name);
        Assert.Equal(TemplateKind.HoldingRegister, t.Rows[0].Kind);
        Assert.Equal(1, t.Rows[0].Multiplier);
    }

    [Fact]
    public void Store_CreateEmpty_Duplicate_Delete()
    {
        var store = new DeviceTemplateStore(_dir);
        var a = store.CreateEmpty([]);
        Assert.Empty(a.Rows);
        Assert.Equal(DeviceTemplateStore.NewTemplateName, a.Name);
        a.Rows.Add(Row("1"));
        store.Save(a);

        var b = store.Duplicate(a, [a.Name]);
        Assert.Equal(a.Name + " (kopya)", b.Name);
        Assert.NotEqual(a.FilePath, b.FilePath);
        Assert.Single(b.Rows);
        Assert.Equal(2, store.LoadAll(out _).Count);

        store.Delete(a);
        Assert.True(File.Exists(b.FilePath));
        Assert.Null(a.FilePath);
        var left = Assert.Single(store.LoadAll(out _));
        Assert.Equal(b.Name, left.Name);
    }

    [Fact]
    public void Store_ExportImport_UniqueName()
    {
        var store = new DeviceTemplateStore(_dir);
        var t = new DeviceTemplate { Name = "Cihaz: A/B" };
        t.Rows.Add(Row("7", unit: "bar"));
        store.Save(t);
        Assert.Equal("Cihaz_ A_B.json", Path.GetFileName(t.FilePath!));

        var export = Path.Combine(_dir, "dis.json.txt");
        store.Export(t, export);
        var imported = store.Import(export, [t.Name]);
        Assert.Equal("Cihaz: A/B (2)", imported.Name);
        Assert.Equal("bar", imported.Rows[0].Unit);
        Assert.Equal(2, store.LoadAll(out _).Count);
    }

    [Fact]
    public void Store_Import_RejectsInvalidFile()
    {
        Directory.CreateDirectory(_dir);
        var bad = Path.Combine(_dir, "x.txt");
        File.WriteAllText(bad, "merhaba");
        var store = new DeviceTemplateStore(_dir);
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => store.Import(bad, []));
    }

    [Fact]
    public void UniqueName_Increments()
    {
        Assert.Equal("A", DeviceTemplateStore.UniqueName("A", []));
        Assert.Equal("A (2)", DeviceTemplateStore.UniqueName("A", ["a"]));
        Assert.Equal("A (3)", DeviceTemplateStore.UniqueName("A", ["A", "A (2)"]));
    }
}
