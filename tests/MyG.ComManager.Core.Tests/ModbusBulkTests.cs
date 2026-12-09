using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Core.Tests;

public class ModbusBulkTests
{
    [Fact]
    public void Split_120RegistersInOneBlock_300InThree()
    {
        Assert.Equal([new ModbusBlock(0x1000, 120)], ModbusBulk.Split(0x1000, 120, ModbusRtu.MaxReadRegisters));
        Assert.Equal([new ModbusBlock(0, 125), new ModbusBlock(125, 125), new ModbusBlock(250, 50)], ModbusBulk.Split(0, 300, 125));
    }

    [Fact]
    public void Split_Rejects()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusBulk.Split(0, 0, 125));
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusBulk.Split(0xFFF0, 100, 125));
    }

    [Fact]
    public void Runs_GroupsContiguousAndSplits()
    {
        ModbusPoint[] pts = [new(10, 1), new(11, 2), new(12, 3), new(20, 9), new(13, 4), new(11, 22)];
        var runs = ModbusBulk.Runs(pts, 3);
        Assert.Equal(3, runs.Count);
        Assert.Equal((ushort)10, runs[0].Address);
        Assert.Equal(new ushort[] { 1, 22, 3 }, runs[0].Values); // 11 tekrarında son değer
        Assert.Equal((ushort)13, runs[1].Address);
        Assert.Equal(new ushort[] { 4 }, runs[1].Values);
        Assert.Equal((ushort)20, runs[2].Address);
    }
}

public class ModbusSnapshotTests
{
    [Fact]
    public void Csv_RoundTrip_Registers()
    {
        var snap = new ModbusSnapshot
        {
            Slave = 2,
            Function = ModbusFunction.ReadHoldingRegisters,
            Points = [new(0x1000, 1234), new(0x1001, 0xFFFF)],
        };
        var csv = snap.ToCsv();
        Assert.Contains("4096;0x1000;D0;1234;0x04D2;1234", csv);
        Assert.Contains("4097;0x1001;D1;65535;0xFFFF;-1", csv);
        var back = ModbusSnapshot.ParseCsv(csv);
        Assert.False(back.IsBits);
        Assert.Equal((byte)2, back.Slave);
        Assert.Equal(ModbusFunction.ReadHoldingRegisters, back.Function);
        Assert.Equal(snap.Points, back.Points);
    }

    [Fact]
    public void Csv_RoundTrip_Bits()
    {
        var snap = new ModbusSnapshot { IsBits = true, Points = [new(0x0800, 1), new(0x0801, 0)] };
        var back = ModbusSnapshot.ParseCsv(snap.ToCsv());
        Assert.True(back.IsBits);
        Assert.Equal(snap.Points, back.Points);
    }

    [Fact]
    public void Csv_HandWritten_NoHeader_CommaAndDeltaNames()
    {
        var back = ModbusSnapshot.ParseCsv("D10,100\nD11,-1\n0x1010,0x20\n");
        Assert.Equal([new ModbusPoint(0x100A, 100), new ModbusPoint(0x100B, 0xFFFF), new ModbusPoint(0x1010, 0x20)], back.Points);
    }

    [Fact]
    public void Csv_HeaderPicksColumnsByName()
    {
        var back = ModbusSnapshot.ParseCsv("Açıklama;Değer;Adres\nhız;1500;D200\n");
        Assert.Equal([new ModbusPoint(0x10C8, 1500)], back.Points);
    }

    [Fact]
    public void Csv_ErrorsHaveLineNumbers()
    {
        var ex = Assert.Throws<FormatException>(() => ModbusSnapshot.ParseCsv("Adres;Değer\n1;2\nD99999;3\n"));
        Assert.Contains("Satır 3", ex.Message);
        Assert.Throws<FormatException>(() => ModbusSnapshot.ParseCsv("# sadece yorum\n"));
        Assert.Contains("Satır 2", Assert.Throws<FormatException>(() => ModbusSnapshot.ParseCsv("Adres;Değer\n1;70000\n")).Message);
    }
}
