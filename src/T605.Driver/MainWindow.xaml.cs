using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using T605.Driver.ViewModels;
using T605.Driver.Views;
using T605.Driver.Services;

namespace T605.Driver;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly UserControl[] _pages;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Windows.Forms.ContextMenuStrip? _trayMenu;
    private System.Windows.Forms.ToolStripMenuItem? _trayToggle;
    private System.Windows.Forms.ToolStripMenuItem? _trayOpen;
    private bool _exiting;
    private bool _trayHintShown;

    public MainWindow(bool startMinimized = false)
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
        _pages =
        [
            new OverviewPage(),
            new PenPage(),
            new CalibrationPage(),
            new ButtonsPage(),
            new MappingPage(),
            new DiagnosticsPage(),
            new GeneralPage()
        ];
        foreach (var page in _pages)
            page.DataContext = _vm;
        _vm.PropertyChanged += Vm_PropertyChanged;
        PageHost.Content = _pages[_vm.SelectedPage];
        CreateTrayIcon();
        if (startMinimized)
        {
            ShowInTaskbar = false;
            Visibility = Visibility.Hidden;
        }
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedPage))
        {
            int i = Math.Clamp(_vm.SelectedPage, 0, _pages.Length - 1);
            PageHost.Content = _pages[i];
            // Новый раздел всегда открывается с начала. Иначе WPF может
            // прокрутить ScrollViewer к первому получившему фокус ползунку.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var viewer = FindScrollViewer(PageHost);
                if (viewer != null)
                {
                    viewer.ScrollToVerticalOffset(0);
                    viewer.ScrollToHorizontalOffset(0);
                }
            }));
        }
        else if (e.PropertyName == nameof(MainViewModel.IsRunning) && _trayToggle != null)
        {
            _trayToggle.Text = _vm.IsRunning ? "Остановить драйвер" : "Запустить драйвер";
            UpdateTrayText();
        }
    }

    private void CreateTrayIcon()
    {
        _trayMenu = new System.Windows.Forms.ContextMenuStrip();
        _trayOpen = new System.Windows.Forms.ToolStripMenuItem("Открыть T605 Studio");
        _trayOpen.Font = new System.Drawing.Font(_trayOpen.Font, System.Drawing.FontStyle.Bold);
        _trayOpen.Click += (_, _) => Dispatcher.BeginInvoke(ShowFromTray);
        _trayToggle = new System.Windows.Forms.ToolStripMenuItem(_vm.IsRunning ? "Остановить драйвер" : "Запустить драйвер");
        _trayToggle.Click += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _vm.ToggleEngineCommand.Execute(null);
            _trayToggle!.Text = _vm.IsRunning ? "Остановить драйвер" : "Запустить драйвер";
            UpdateTrayText();
        });
        var settingsItem = new System.Windows.Forms.ToolStripMenuItem("Настройки…");
        settingsItem.Click += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            ShowFromTray();
            _vm.SelectedPage = 6;
        });
        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => Dispatcher.BeginInvoke(ExitApplication);
        _trayMenu.Items.Add(_trayOpen);
        _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _trayMenu.Items.Add(_trayToggle);
        _trayMenu.Items.Add(settingsItem);
        _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);

        System.Drawing.Icon icon;
        try { icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? System.Drawing.SystemIcons.Application; }
        catch { icon = System.Drawing.SystemIcons.Application; }
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon,
            Text = "T605 Studio — драйвер пера T501/T605",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowFromTray);
    }

    private void UpdateTrayText()
    {
        if (_trayIcon == null)
            return;
        string state = _vm.IsRunning ? _vm.StatusText : "остановлен";
        string text = $"T605 Studio · {state}";
        _trayIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    private void ShowFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeIcon != null)
            MaximizeIcon.Data = Geometry.Parse(WindowState == WindowState.Maximized
                ? "M 3,0.5 L 10.5,0.5 L 10.5,8 M 0.5,3 L 8,3 L 8,10.5 L 0.5,10.5 Z"
                : "M 0.5,0.5 L 10.5,0.5 L 10.5,10.5 L 0.5,10.5 Z");
        if (RootBorder != null)
            RootBorder.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(0) : new Thickness(1);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
            return;
        if (_vm.Settings.Output.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            if (!_trayHintShown && _trayIcon != null)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(1800, "T605 Studio", "Драйвер продолжает работать в трее. Выход — через меню значка.", System.Windows.Forms.ToolTipIcon.Info);
            }
            return;
        }
        ExitApplication();
    }

    private void ExitApplication()
    {
        if (_exiting)
            return;
        _exiting = true;
        try
        {
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _trayMenu?.Dispose();
            _vm.Shutdown();
        }
        finally
        {
            Close();
            System.Windows.Application.Current.Shutdown(0);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        // Скруглённые углы Windows 11 для окна без стандартной рамки.
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int preference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
        }
        catch { }
    }

    // Небольшие вспомогательные методы для автоматических снимков интерфейса.
    public void SelectPageForTest(int page)
    {
        _vm.SelectedPage = Math.Clamp(page, 0, _pages.Length - 1);
    }

    public void ScrollPageForTest(double offset)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var viewer = FindScrollViewer(PageHost);
            viewer?.ScrollToVerticalOffset(offset);
        }));
    }

    public void StartDemoForTest()
    {
        _vm.StartPreviewDemo();
    }

    /// <summary>Внутренняя сквозная проверка команд интерфейса (флаг --ui-smoke).</summary>
    public async Task RunUiSmokeAsync()
    {
        var sb = new System.Text.StringBuilder();
        bool ok = true;
        void Record(string name, bool condition)
        {
            sb.AppendLine((condition ? "PASS " : "FAIL ") + name);
            ok &= condition;
        }
        async Task<bool> Wait(Func<bool> condition, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                await Task.Delay(40);
            }
            return condition();
        }
        try
        {
            Record("движок автоматически запускается", await Wait(() => _vm.IsRunning, 2500));
            Record("планшет обнаружен и подключён", await Wait(() => _vm.IsConnected, 2500));
            Record("состояние в интерфейсе: " + _vm.StatusText, _vm.StatusText.Contains("подключ", StringComparison.OrdinalIgnoreCase));

            _vm.ToggleEngineCommand.Execute(null);
            await Task.Delay(200);
            Record("кнопка Стоп останавливает драйвер", !_vm.IsRunning);

            _vm.ToggleEngineCommand.Execute(null);
            Record("кнопка Запустить снова поднимает драйвер", await Wait(() => _vm.IsRunning && _vm.IsConnected, 3000));

            _vm.SetModeCommand.Execute("mouse");
            bool mouseApplied = await Wait(() => _vm.IsMouseMode && _vm.Telemetry.Mode == T605.Core.OutputMode.Mouse, 2000);
            Record("переключение в режим мыши применяется движком", mouseApplied);
            _vm.SetModeCommand.Execute("pen");
            bool penApplied = await Wait(() => _vm.IsPenMode && _vm.Telemetry.Mode == T605.Core.OutputMode.PenInk, 2000);
            Record($"возврат в режим Windows Ink применяется движком [settings={_vm.Settings.Output.Mode}, telemetry={_vm.Telemetry.Mode}, error={_vm.LastError}]", penApplied);

            double oldGamma = _vm.Settings.Pressure.Gamma;
            _vm.Settings.Pressure.Gamma = 1.42;
            await Task.Delay(450);
            bool gammaApplied = Math.Abs(_vm.Engine.CurrentReportedGammaForTest() - 1.42) < 0.001;
            Record("изменение ползунка гаммы доходит до фонового потока", gammaApplied);
            bool gammaSaved = File.Exists(_vm.SettingsPath) && File.ReadAllText(_vm.SettingsPath).Contains("1.42");
            Record("изменение настройки сохраняется в JSON", gammaSaved);
            _vm.Settings.Pressure.Gamma = oldGamma;
            await Task.Delay(350);

            string? autoCmd = AutoStartService.BuildAutostartCommand();
            Record("автозагрузка использует wscript + скрытый VBS-лаунчер: " + (autoCmd ?? "null"),
                autoCmd != null && autoCmd.IndexOf("wscript.exe", StringComparison.OrdinalIgnoreCase) >= 0
                && autoCmd.IndexOf("T605 Studio.vbs", StringComparison.OrdinalIgnoreCase) >= 0);

            _vm.Engine.StartPenCapture();
            await Task.Delay(180);
            string? rawPath = _vm.Engine.StopPenCapture();
            bool rawReportOk = rawPath != null && File.Exists(rawPath) &&
                               File.ReadAllText(rawPath).StartsWith("time_ms,valid,raw_x");
            Record("запись сырого HID создаёт CSV с заголовком: " + (rawPath ?? "null"), rawReportOk);
            try { if (rawPath != null) File.Delete(rawPath); } catch { }

            var before = _vm.Telemetry;
            _vm.StartPreviewDemo();
            Record("демо-штрих запускается", await Wait(() => _vm.IsDemoRunning, 1000));
            Record("демо-штрих завершается", await Wait(() => !_vm.IsDemoRunning, 6000));
            await Task.Delay(200);
            Record("после демо состояние движка восстановлено", _vm.StatusText != "Демо-штрих" && _vm.StatusText.Contains("подключ", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Record("исключение UI smoke: " + ex.Message, false);
        }
        string report = sb.ToString() + (ok ? "RESULT=PASS" : "RESULT=FAIL");
        foreach (string dir in new[] { AppContext.BaseDirectory, Path.GetTempPath() })
        {
            try
            {
                File.WriteAllText(Path.Combine(dir, "t605_ui_smoke.log"), report);
                break;
            }
            catch { }
        }
        ExitApplication();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
                return viewer;
            var nested = FindScrollViewer(child);
            if (nested != null)
                return nested;
        }
        return null;
    }
}
