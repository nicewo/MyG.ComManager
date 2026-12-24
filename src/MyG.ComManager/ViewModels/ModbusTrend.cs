using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.ViewModels;

/// <summary>Cihaz şablonu sekmesindeki canlı trend: grafikte izlenen satırlar, zaman penceresi, duraklat, CSV.</summary>
public sealed partial class ModbusViewModel
{
    private readonly TrendStore _trend = new();

    /// <summary>Grafikte çizilen seriler (TrendView buna bağlanır).</summary>
    public ObservableCollection<TrendSeries> ChartSeries { get; } = [];

    /// <summary>Seri listesi: renk, ad, son değer, CSV işareti.</summary>
    public ObservableCollection<TrendLegendItem> TrendLegend { get; } = [];

    public bool HasTrend => TrendLegend.Count > 0;

    public IReadOnlyList<Option<int>> TrendWindows { get; } =
    [
        new(60, "1 dk"),
        new(300, "5 dk"),
        new(1800, "30 dk"),
        new(7200, "2 saat"),
    ];

    [ObservableProperty] public partial int TrendWindowSeconds { get; set; } = 300;
    [ObservableProperty] public partial bool TrendPaused { get; set; }

    /// <summary>"Grafik" kutusu: seri ekler/çıkarır. Dolu (6 seri) ise reddeder.</summary>
    internal void SetRowChart(TemplateRowVm row, bool on)
    {
        if (on)
        {
            if (!AttachTrend(row))
            {
                Fail($"En çok {TrendStore.MaxSeries} seri grafikte izlenebilir.");
                return;
            }
        }
        else
        {
            DetachTrend(row);
        }
        row.Model.Chart = on;
        SaveTemplate();
    }

    private bool AttachTrend(TemplateRowVm row)
    {
        if (row.Series is not null) return true;
        var series = _trend.TryAdd(row.Name, row.Unit);
        if (series is null)
        {
            row.Model.Chart = false;
            return false;
        }
        row.Series = series;
        ChartSeries.Add(series);
        TrendLegend.Add(new TrendLegendItem(row));
        OnPropertyChanged(nameof(HasTrend));
        row.RaiseChartChanged();
        return true;
    }

    private void DetachTrend(TemplateRowVm row)
    {
        if (row.Series is not { } series) return;
        _trend.Remove(series);
        ChartSeries.Remove(series);
        var item = TrendLegend.FirstOrDefault(l => ReferenceEquals(l.Series, series));
        if (item is not null) TrendLegend.Remove(item);
        row.Series = null;
        OnPropertyChanged(nameof(HasTrend));
        row.RaiseChartChanged();
    }

    private void ResetTrend()
    {
        foreach (var r in TemplateRows) r.Series = null;
        _trend.Clear();
        ChartSeries.Clear();
        TrendLegend.Clear();
        OnPropertyChanged(nameof(HasTrend));
    }

    [RelayCommand]
    private void ClearTrend() => _trend.ClearSamples();

    public string SuggestedTrendCsvName() => $"trend_{DateTime.Now:yyyyMMdd_HHmmss}.csv";

    /// <summary>Seçili (CSV kutusu işaretli) serileri kaydeder.</summary>
    public void ExportTrendCsv(string path)
    {
        var chosen = TrendLegend.Where(l => l.InCsv).Select(l => l.Series).ToList();
        if (chosen.Count == 0)
        {
            Fail("CSV için en az bir seri seçili olmalı.");
            return;
        }
        try
        {
            TrendCsv.Save(path, chosen);
            LastOk = true;
            LastResult = $"Trend CSV'ye kaydedildi: {Path.GetFileName(path)} ({chosen.Count} seri)";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"CSV kaydedilemedi: {ex.Message}");
        }
    }
}
