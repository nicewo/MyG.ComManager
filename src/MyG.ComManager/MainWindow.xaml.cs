using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MyG.ComManager.ViewModels;

namespace MyG.ComManager;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int WmDeviceChange = 0x0219;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _deviceDebounce;
    private ScrollViewer? _terminalScroll;
    private bool _scrollPending;
    private bool _cleanupDone;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        ModeSerial.IsChecked = vm.Mode == ConnectionMode.Serial;
        ModeHid.IsChecked = vm.Mode == ConnectionMode.Hid;
        SyncRadios();
        // Görünüm modeli kipleri kendisi değiştirebilir (ör. algılama sonucu "Bağlan"): seçim düğmelerini eşitle
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Mode) or nameof(MainViewModel.IsModbusPage) or nameof(MainViewModel.SendHex)) SyncRadios();
        };
        vm.Modbus.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ModbusViewModel.View) or nameof(ModbusViewModel.BulkSingleWrites)) SyncRadios();
        };
        if (vm.Modbus.Scan is { } scan) scan.LogAdded += () => ScrollToEnd(ScanLog);
        vm.Modbus.Confirm = question =>
            MessageBox.Show(this, question, "Toplu yazma onayı", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;


        // Takma/çıkarma olayları art arda gelir: son olaydan 600 ms sonra bir kez yenile
        _deviceDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, async (_, _) =>
        {
            _deviceDebounce!.Stop();
            await _vm.OnDevicesChangedAsync();
        }, Dispatcher) { IsEnabled = false };

        vm.LinesFlushed += ScheduleScroll;
        vm.Modbus.TrafficAdded += ScheduleTrafficScroll;
        ModbusWriteBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && vm.Modbus.WriteCommand.CanExecute(null))
            {
                vm.Modbus.WriteCommand.Execute(null);
                e.Handled = true;
            }
        };
        SendBox.PreviewKeyDown += OnSendBoxKey;
        PreviewKeyDown += OnWindowKey;
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopyLines(), (_, e) => e.CanExecute = Terminal.IsKeyboardFocusWithin));

        SourceInitialized += (_, _) =>
        {
            ApplyDwmStyle();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
        };
        StateChanged += (_, _) => UpdateMaximizedLook();
        ContentRendered += async (_, _) =>
        {
            await vm.InitializeAsync();
            SendBox.Focus();
        };
    }

    /// <summary>Windows bir cihaz takıldı/çıkarıldı dediğinde (COM ve HID) listeleri yenile.</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange)
        {
            _deviceDebounce.Stop();
            _deviceDebounce.Start();
        }
        return IntPtr.Zero;
    }

    // ---------------- Terminal ----------------

    private void ScheduleScroll()
    {
        if (!_vm.AutoScroll || _scrollPending) return;
        _scrollPending = true;
        // Yerleşim bittikten sonra kaydır; çok veri gelirken her satırda değil, kare başına bir kez
        Dispatcher.BeginInvoke(() =>
        {
            _scrollPending = false;
            _terminalScroll ??= FindChild<ScrollViewer>(Terminal);
            _terminalScroll?.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private void CopyLines()
    {
        var lines = Terminal.SelectedItems.Count > 0
            ? Terminal.SelectedItems.Cast<TerminalLine>().OrderBy(l => _vm.Lines.IndexOf(l))
            : _vm.Lines.AsEnumerable();
        var text = _vm.ExportText(lines, _vm.ShowTimestamps);
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (COMException) { }
    }

    private void OnCopyAll(object sender, RoutedEventArgs e) => CopyLines();

    private void OnSaveLog(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Terminali kaydet",
            Filter = "Metin dosyası (*.txt)|*.txt|Tüm dosyalar (*.*)|*.*",
            FileName = $"uart_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
        };
        if (dlg.ShowDialog(this) == true) _vm.ExportTo(dlg.FileName);
    }

    // ---------------- Klavye ----------------

    private void OnSendBoxKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.None:
                if (_vm.SendCommand.CanExecute(null)) _vm.SendCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up:
                _vm.NavigateHistory(older: true);
                SendBox.CaretIndex = SendBox.Text.Length;
                e.Handled = true;
                break;
            case Key.Down:
                _vm.NavigateHistory(older: false);
                SendBox.CaretIndex = SendBox.Text.Length;
                e.Handled = true;
                break;
        }
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && _vm.IsModbusPage && _vm.Modbus.ReadOnceCommand.CanExecute(null))
        {
            _vm.Modbus.ReadOnceCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _vm.ClearCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---------------- Modbus ----------------

    private ScrollViewer? _trafficScroll;
    private bool _trafficScrollPending;

    private void ScheduleTrafficScroll()
    {
        if (_trafficScrollPending) return;
        _trafficScrollPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _trafficScrollPending = false;
            _trafficScroll ??= FindChild<ScrollViewer>(ModbusTraffic);
            _trafficScroll?.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private void OnModbusRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ModbusTable.SelectedItem is ModbusRow row)
        {
            _vm.Modbus.PrepareWrite(row);
            ModbusWriteBox.Focus();
            ModbusWriteBox.SelectAll();
        }
    }

    private void OnCopyModbusTraffic(object sender, RoutedEventArgs e)
    {
        var text = _vm.Modbus.ExportTraffic();
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (COMException) { }
    }

    private void OnModbusLive(object sender, RoutedEventArgs e) => _vm.Modbus.View = ModbusView.Live;

    private void OnModbusBulk(object sender, RoutedEventArgs e) => _vm.Modbus.View = ModbusView.Bulk;

    private void OnModbusScan(object sender, RoutedEventArgs e) => _vm.Modbus.View = ModbusView.Scan;

    private void OnModbusTemplate(object sender, RoutedEventArgs e) => _vm.Modbus.View = ModbusView.Template;

    private void OnTemplateImport(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Cihaz şablonunu içe aktar",
            Filter = "Şablon (*.json)|*.json|Tüm dosyalar (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true) _vm.Modbus.ImportTemplate(dlg.FileName);
    }

    private void OnTemplateExport(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Cihaz şablonunu dışa aktar",
            Filter = "Şablon (*.json)|*.json",
            FileName = _vm.Modbus.SuggestedTemplateFileName(),
        };
        if (dlg.ShowDialog(this) == true) _vm.Modbus.ExportTemplate(dlg.FileName);
    }

    private void OnTrendExport(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Trendi CSV olarak kaydet",
            Filter = "CSV (*.csv)|*.csv",
            FileName = _vm.Modbus.SuggestedTrendCsvName(),
        };
        if (dlg.ShowDialog(this) == true) _vm.Modbus.ExportTrendCsv(dlg.FileName);
    }

    private void SyncRadios()
    {
        ModeSerial.IsChecked = _vm.Mode == ConnectionMode.Serial;
        ModeHid.IsChecked = _vm.Mode == ConnectionMode.Hid;
        PageTerminal.IsChecked = !_vm.IsModbusPage;
        PageModbus.IsChecked = _vm.IsModbusPage;
        SendTextMode.IsChecked = !_vm.SendHex;
        SendHexMode.IsChecked = _vm.SendHex;
        ModbusLive.IsChecked = _vm.Modbus.View == ModbusView.Live;
        ModbusBulkTab.IsChecked = _vm.Modbus.View == ModbusView.Bulk;
        ModbusScanTab.IsChecked = _vm.Modbus.View == ModbusView.Scan;
        ModbusTemplateTab.IsChecked = _vm.Modbus.View == ModbusView.Template;
        BulkMulti.IsChecked = !_vm.Modbus.BulkSingleWrites;
        BulkSingle.IsChecked = _vm.Modbus.BulkSingleWrites;
    }

    private void ScrollToEnd(ListBox list) =>
        Dispatcher.BeginInvoke(() => FindChild<ScrollViewer>(list)?.ScrollToEnd(), DispatcherPriority.Background);

    private void OnBulkMulti(object sender, RoutedEventArgs e) => _vm.Modbus.BulkSingleWrites = false;

    private void OnBulkSingle(object sender, RoutedEventArgs e) => _vm.Modbus.BulkSingleWrites = true;

    private void OnBulkImport(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Modbus değerlerini içe aktar",
            Filter = "CSV / metin (*.csv;*.txt)|*.csv;*.txt|Tüm dosyalar (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true) _vm.Modbus.ImportCsv(dlg.FileName);
    }

    private void OnBulkExport(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Modbus değerlerini dışa aktar",
            Filter = "CSV (*.csv)|*.csv",
            FileName = _vm.Modbus.SuggestedCsvName(),
        };
        if (dlg.ShowDialog(this) == true) _vm.Modbus.ExportCsv(dlg.FileName);
    }

    // ---------------- Kip seçimleri ----------------

    private void OnPageTerminal(object sender, RoutedEventArgs e) => _vm.IsModbusPage = false;

    private void OnPageModbus(object sender, RoutedEventArgs e) => _vm.IsModbusPage = true;

    private void OnModeSerial(object sender, RoutedEventArgs e) => _vm.Mode = ConnectionMode.Serial;

    private void OnModeHid(object sender, RoutedEventArgs e) => _vm.Mode = ConnectionMode.Hid;

    private void OnSendText(object sender, RoutedEventArgs e) => _vm.SendHex = false;

    private void OnSendHex(object sender, RoutedEventArgs e) => _vm.SendHex = true;

    // ---------------- Pencere ----------------

    /// <summary>Windows 11: yuvarlak köşe + koyu sistem menüsü/çerçeve. Windows 10'da sessizce yok sayılır.</summary>
    private void ApplyDwmStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var round = DwmwcpRound;
        var dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    /// <summary>
    /// Ekranı kaplayınca Windows pencereyi kenar kalınlığı kadar ekran dışına taşırır; içerik kesilmesin diye
    /// o kadar iç boşluk verilir. Büyüt/geri al simgesi de değişir.
    /// </summary>
    private void UpdateMaximizedLook()
    {
        var max = WindowState == WindowState.Maximized;
        var f = SystemParameters.WindowResizeBorderThickness;
        RootBorder.Margin = max ? new Thickness(f.Left + 4, f.Top + 4, f.Right + 4, f.Bottom + 4) : new Thickness(0);
        RootBorder.BorderThickness = new Thickness(max ? 0 : 1);
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? "Önceki boyut" : "Ekranı kapla";
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>X ile kapatılınca port düzgün kapatılır, ayarlar kaydedilir, indirilen güncelleme kurulur.</summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_cleanupDone)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        ClosingOverlay.Visibility = Visibility.Visible;
        IsEnabled = false;
        try
        {
            // Port kapatma takılırsa (bazı USB-seri sürücüleri) en fazla 5 sn bekle, sonra yine kapat
            await Task.WhenAny(_vm.ShutdownAsync(), Task.Delay(TimeSpan.FromSeconds(5)));
        }
        catch (Exception)
        {
            // Kapanışta hata olsa da pencere kapanmalı
        }
        finally
        {
            _cleanupDone = true;
            // Close() kapanma olayının içinden çağrılamaz (bağlantı zaten kesikken ShutdownAsync anında biter ve
            // buraya Closing sürerken gelinir: WPF InvalidOperationException atar, pencere "kapatılıyor"da kalırdı).
            // Olay bittikten sonra kapat.
            _ = Dispatcher.BeginInvoke(Close, DispatcherPriority.Background);
        }
    }
}
