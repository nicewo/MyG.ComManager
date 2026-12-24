using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Controls;

/// <summary>Seri renkleri (en çok 6 seri; sıra <see cref="TrendSeries.Slot"/>).</summary>
public static class TrendPalette
{
    private static readonly Color[] Colors =
    [
        Color.FromRgb(0x2D, 0x9C, 0xFF), // mavi
        Color.FromRgb(0xFF, 0x8A, 0x1F), // turuncu
        Color.FromRgb(0x3D, 0xD6, 0x8C), // yeşil
        Color.FromRgb(0xF5, 0xC4, 0x51), // sarı
        Color.FromRgb(0xC0, 0x84, 0xFC), // mor
        Color.FromRgb(0xFF, 0x5D, 0x5D), // kırmızı
    ];

    private static readonly Brush[] Brushes = Colors.Select(c =>
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return (Brush)b;
    }).ToArray();

    public static Color ColorFor(int slot) => Colors[Math.Clamp(slot, 0, Colors.Length - 1)];
    public static Brush BrushFor(int slot) => Brushes[Math.Clamp(slot, 0, Brushes.Length - 1)];
}

/// <summary>
/// Paketsiz canlı trend çizimi (OnRender): kayan zaman penceresi, otomatik dikey ölçek, imleçte değer.
/// Okuma hatası olan örnekte çizgi kesilir.
/// </summary>
public sealed class TrendView : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IEnumerable<TrendSeries>), typeof(TrendView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSeriesChanged));

    public static readonly DependencyProperty WindowSecondsProperty = DependencyProperty.Register(
        nameof(WindowSeconds), typeof(double), typeof(TrendView),
        new FrameworkPropertyMetadata(300d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PausedProperty = DependencyProperty.Register(
        nameof(Paused), typeof(bool), typeof(TrendView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnPausedChanged));

    private static readonly Brush BackBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1B)));
    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E)));
    private static readonly Brush CursorBack = Freeze(new SolidColorBrush(Color.FromArgb(0xEE, 0x1F, 0x23, 0x29)));
    private static readonly Pen GridPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x32, 0x3A)), 1));
    private static readonly Pen CursorPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen BoxPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x38, 0x40, 0x4A)), 1));
    private static readonly Typeface Face = new("Segoe UI");

    private const double Left = 62, Right = 10, Top = 8, Bottom = 22;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTime _frozenNow = DateTime.Now;
    private Point? _mouse;

    public TrendView()
    {
        ClipToBounds = true;
        MinHeight = 120;
        _timer.Tick += (_, _) =>
        {
            if (!Paused && IsVisible) InvalidateVisual();
        };
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    public IEnumerable<TrendSeries>? Series
    {
        get => (IEnumerable<TrendSeries>?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public double WindowSeconds
    {
        get => (double)GetValue(WindowSecondsProperty);
        set => SetValue(WindowSecondsProperty, value);
    }

    public bool Paused
    {
        get => (bool)GetValue(PausedProperty);
        set => SetValue(PausedProperty, value);
    }

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private static Pen FreezePen(Pen p)
    {
        p.Freeze();
        return p;
    }

    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (TrendView)d;
        if (e.OldValue is INotifyCollectionChanged oldC) oldC.CollectionChanged -= view.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newC) newC.CollectionChanged += view.OnCollectionChanged;
    }

    private static void OnPausedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) ((TrendView)d)._frozenNow = DateTime.Now;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouse = null;
        InvalidateVisual();
    }

    private FormattedText Text(string s, double size, Brush brush)
        => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(BackBrush, null, new Rect(0, 0, w, h));
        var plot = new Rect(Left, Top, Math.Max(w - Left - Right, 1), Math.Max(h - Top - Bottom, 1));

        var series = Series?.ToList() ?? [];
        if (series.Count == 0)
        {
            var msg = Text("Grafik için satırdaki \"Grafik\" kutusunu işaretle.", 12, TextBrush);
            dc.DrawText(msg, new Point((w - msg.Width) / 2, (h - msg.Height) / 2));
            return;
        }

        var span = Math.Max(WindowSeconds, 1);
        var now = Paused ? _frozenNow : DateTime.Now;
        var from = now.AddSeconds(-span);
        var windows = series.Select(s => s.Window(from, now)).ToList();
        var axis = TrendScale.Compute(windows.SelectMany(a => a.Where(x => !x.IsGap).Select(x => x.Value)));
        var range = axis.Max - axis.Min;

        double X(DateTime t) => plot.Left + (t - from).TotalSeconds / span * plot.Width;
        double Y(double v) => plot.Top + (axis.Max - v) / range * plot.Height;

        // Dikey ölçek çizgileri
        foreach (var tick in axis.Ticks())
        {
            var y = Y(tick);
            dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text(tick.ToString("G6", CultureInfo.CurrentCulture), 11, TextBrush);
            dc.DrawText(label, new Point(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        // Zaman ekseni
        const int divisions = 6;
        var timeFormat = span <= 300 ? "HH:mm:ss" : "HH:mm";
        for (var i = 0; i <= divisions; i++)
        {
            var t = from.AddSeconds(span * i / divisions);
            var x = X(t);
            dc.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var label = Text(t.ToString(timeFormat, CultureInfo.CurrentCulture), 11, TextBrush);
            var lx = Math.Clamp(x - label.Width / 2, 0, Math.Max(w - label.Width, 0));
            dc.DrawText(label, new Point(lx, plot.Bottom + 4));
        }

        // Seriler
        dc.PushClip(new RectangleGeometry(plot));
        for (var i = 0; i < series.Count; i++)
        {
            var brush = TrendPalette.BrushFor(series[i].Slot);
            var pen = new Pen(brush, 1.6) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var run = new List<Point>();

                void Flush()
                {
                    if (run.Count == 1) dc.DrawEllipse(brush, null, run[0], 2.2, 2.2);
                    else if (run.Count > 1)
                    {
                        ctx.BeginFigure(run[0], false, false);
                        ctx.PolyLineTo(run.Skip(1).ToList(), true, true);
                    }
                    run.Clear();
                }

                foreach (var s in windows[i])
                {
                    if (s.IsGap) Flush();
                    else run.Add(new Point(X(s.Time), Y(s.Value)));
                }
                Flush();
            }
            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
        dc.Pop();

        DrawCursor(dc, plot, series, from, span);
    }

    private void DrawCursor(DrawingContext dc, Rect plot, List<TrendSeries> series, DateTime from, double span)
    {
        if (_mouse is not { } m || !plot.Contains(m)) return;
        dc.DrawLine(CursorPen, new Point(m.X, plot.Top), new Point(m.X, plot.Bottom));
        var t = from.AddSeconds((m.X - plot.Left) / plot.Width * span);
        var tolerance = TimeSpan.FromSeconds(span / 40);

        var lines = new List<(string Text, Brush Brush)> { (t.ToString("HH:mm:ss", CultureInfo.CurrentCulture), TextBrush) };
        foreach (var s in series)
        {
            var near = s.Nearest(t);
            string value;
            if (near is not { } n || (n.Time - t).Duration() > tolerance) value = "—";
            else if (n.IsGap) value = "okunamadı";
            else value = n.Value.ToString("G6", CultureInfo.CurrentCulture) + (string.IsNullOrWhiteSpace(s.Unit) ? "" : " " + s.Unit.Trim());
            lines.Add(($"{s.Name}: {value}", TrendPalette.BrushFor(s.Slot)));
        }

        var texts = lines.Select(l => Text(l.Text, 12, l.Brush)).ToList();
        var boxW = texts.Max(x => x.Width) + 16;
        var boxH = texts.Sum(x => x.Height) + 10;
        var bx = m.X + 14 + boxW > plot.Right ? m.X - 14 - boxW : m.X + 14;
        var by = Math.Clamp(m.Y - boxH / 2, plot.Top, Math.Max(plot.Bottom - boxH, plot.Top));
        dc.DrawRoundedRectangle(CursorBack, BoxPen, new Rect(bx, by, boxW, boxH), 4, 4);
        var y = by + 5;
        foreach (var tx in texts)
        {
            dc.DrawText(tx, new Point(bx + 8, y));
            y += tx.Height;
        }
    }
}
