using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using T605.Core;
using T605.Driver.Services;

namespace T605.Driver.ViewModels;

public sealed record MonitorOption(string DeviceName, string DisplayName);

public sealed record NavItem(int Page, string Title, string Glyph, string Hint);

public sealed class MainViewModel : ObservableObject
{
    private const string AppTitle = "T605 Studio";
    private readonly string _settingsPath;
    private readonly string _logsDirectory;
    private readonly DriverLog _log;
    private readonly DispatcherTimer _settingsTimer;
    private AppSettings _settings;
    private TelemetrySnapshot _telemetry = new();
    private TelemetrySnapshot? _pendingTelemetry;
    private int _telemetryQueued;
    private bool _settingsDirty;
    private int _selectedPage;
    private bool _isDemoRunning;
    private CancellationTokenSource? _demoCts;
    private IReadOnlyList<MonitorOption> _monitors = [];
    private bool _suppressSettingsSideEffects;
    private bool _isCapturingPeak;
    private string _peakCaptureStatus = "Нажмите кнопку, затем сильно прижмите перо на 3 секунды — драйвер сам подберёт 100 % под вашу силу нажатия.";
    private readonly List<int> _peakCaptureZs = new();
    private DispatcherTimer? _peakCaptureTimer;
    private bool _isCapturingRaw;
    private string _rawCaptureStatus = "Запись сохранит все сырые HID-отчёты пера в CSV для точной диагностики.";
    private DispatcherTimer? _rawCaptureTimer;

    public DriverEngine Engine { get; }
    public ObservableCollection<string> LogLines { get; } = new();
    public IReadOnlyList<NavItem> Pages { get; } =
    [
        new(0, "Обзор", "\uE80F", "Состояние драйвера и живой монитор пера"),
        new(1, "Перо и штрих", "\uE70F", "Кривая давления, антидребезг и защита от разрывов"),
        new(2, "Калибровка", "\uE7C9", "Ручная калибровка давления и захват сильного нажатия"),
        new(3, "Кнопки", "\uE765", "Аппаратные клавиши, боковые кнопки и медиа-панель"),
        new(4, "Область и экран", "\uE81D", "Рабочая область, поворот и выбор монитора"),
        new(5, "Диагностика", "\uE9D9", "Счётчики, журнал и сырые HID-отчёты"),
        new(6, "Настройки", "\uE713", "Запуск, автозагрузка, импорт и экспорт")
    ];

    public MainViewModel()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = System.IO.Path.Combine(appData, "T605Driver");
        _logsDirectory = System.IO.Path.Combine(root, "logs");
        _settingsPath = System.IO.Path.Combine(root, "settings.json");

        _settings = SettingsStore.Load(_settingsPath, out string? loadWarning);
        _log = new DriverLog(_logsDirectory, _settings.Output.WriteLogFile);
        _log.LineWritten += OnLogLine;
        if (loadWarning != null)
            _log.Warn(loadWarning);

        AttachSettings(_settings);
        RefreshMonitors();
        _log.Info($"{AppTitle} 1.2.0 · пользовательский драйвер T501 2024 / T605 · 08F2:6811");

        Engine = new DriverEngine(_log, _settings.Clone());
        Engine.Updated += OnEngineUpdated;
        Engine.ModeChanged += OnEngineModeChanged;
        _telemetry = new TelemetrySnapshot
        {
            State = EngineState.Stopped,
            StateText = "Остановлен",
            Detail = "Нажмите «Запустить драйвер», чтобы начать.",
            Mode = _settings.Output.Mode
        };

        _settingsTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _settingsTimer.Tick += (_, _) =>
        {
            if (_settingsDirty)
                SaveAndApplySettings();
        };
        _settingsTimer.Start();

        ToggleEngineCommand = new RelayCommand(ToggleEngine);
        SetModeCommand = new RelayCommand(SetMode);
        ResetSettingsCommand = new RelayCommand(ResetSettings);
        ExportSettingsCommand = new RelayCommand(ExportSettings);
        ImportSettingsCommand = new RelayCommand(ImportSettings);
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder);
        RunDemoCommand = new RelayCommand(() => _ = RunDemoAsync(), () => !IsDemoRunning);
        ClearLogCommand = new RelayCommand(() => LogLines.Clear());
        CopyDiagnosticsCommand = new RelayCommand(CopyDiagnostics);
        RefreshMonitorsCommand = new RelayCommand(RefreshMonitors);
        CapturePeakPressureCommand = new RelayCommand(BeginPeakPressureCapture);
        StartRawCaptureCommand = new RelayCommand(ToggleRawCapture);

        // Синхронизируем автозагрузку с сохранённой настройкой при старте.
        _suppressSettingsSideEffects = true;
        AutoStartService.SetEnabled(_settings.Output.StartWithWindows);
        _suppressSettingsSideEffects = false;

        if (_settings.Output.StartDriverOnLaunch)
            StartEngine();
    }

    public event Action<TelemetrySnapshot>? TelemetryRendered;

    public RelayCommand ToggleEngineCommand { get; }
    public RelayCommand SetModeCommand { get; }
    public RelayCommand ResetSettingsCommand { get; }
    public RelayCommand ExportSettingsCommand { get; }
    public RelayCommand ImportSettingsCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public RelayCommand RunDemoCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand CopyDiagnosticsCommand { get; }
    public RelayCommand RefreshMonitorsCommand { get; }
    public RelayCommand CapturePeakPressureCommand { get; }
    public RelayCommand StartRawCaptureCommand { get; }

    public string VersionText => "1.0";
    public string LogsDirectory => _logsDirectory;
    public string SettingsPath => _settingsPath;
    public string DeviceHeadline => "T501 2024";
    public string DeviceSubline => "Gotop / SZ PENG YI · 08F2:6811";

    public AppSettings Settings
    {
        get => _settings;
        private set
        {
            if (ReferenceEquals(_settings, value))
                return;
            _settings = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TabletButtons));
            OnPropertyChanged(nameof(TopKeys));
            OnPropertyChanged(nameof(IsPenMode));
            OnPropertyChanged(nameof(IsMouseMode));
            OnPropertyChanged(nameof(ModeTitle));
            OnPropertyChanged(nameof(ModeDescription));
        }
    }

    public List<ButtonBinding> TabletButtons => _settings.TabletButtons;
    public List<ButtonBinding> TopKeys => _settings.TopKeys;

    public IReadOnlyList<MonitorOption> Monitors
    {
        get => _monitors;
        private set
        {
            _monitors = value;
            OnPropertyChanged();
        }
    }

    public int SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (_selectedPage == value)
                return;
            _selectedPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(PageSubtitle));
            if (value == 4)
                RefreshMonitors();
        }
    }

    public string PageTitle => Pages.FirstOrDefault(p => p.Page == SelectedPage)?.Title ?? AppTitle;
    public string PageSubtitle => Pages.FirstOrDefault(p => p.Page == SelectedPage)?.Hint ?? "";

    // ───────────────────────── состояние и телеметрия ─────────────────────────

    public bool IsRunning => Engine.IsRunning;
    public bool IsNotRunning => !Engine.IsRunning;
    public bool IsDemoRunning
    {
        get => _isDemoRunning;
        private set
        {
            if (_isDemoRunning == value)
                return;
            _isDemoRunning = value;
            OnPropertyChanged();
            RunDemoCommand.RaiseCanExecuteChanged();
        }
    }

    public string StartButtonText => IsRunning ? "Остановить" : "Запустить драйвер";
    public TelemetrySnapshot Telemetry => _telemetry;
    public EngineState EngineState => _telemetry.State;
    public string StatusText => _telemetry.StateText;
    public string StatusDetail => _telemetry.Detail;
    public string LastError => _telemetry.LastError ?? "";
    public bool HasError => !string.IsNullOrWhiteSpace(_telemetry.LastError);
    public string ActiveDeviceName => string.IsNullOrWhiteSpace(_telemetry.DeviceName) ? DeviceHeadline : _telemetry.DeviceName;

    public Brush StatusBrush => _telemetry.State switch
    {
        EngineState.Connected => Res.Brush("#4DE0C1"),
        EngineState.Searching or EngineState.Initializing or EngineState.Reconnecting => Res.Brush("#FFC857"),
        EngineState.Simulating => Res.Brush("#B7A6FF"),
        _ => Res.Brush("#8A94AB")
    };

    public bool IsConnected => _telemetry.State == EngineState.Connected;
    public bool IsPenMode => Settings.Output.Mode == OutputMode.PenInk;
    public bool IsMouseMode => Settings.Output.Mode == OutputMode.Mouse;
    public string ModeTitle => IsPenMode ? "Windows Ink · перо" : "Мышь · совместимость";
    public string ModeDescription => IsPenMode
        ? "Перо с давлением 0…1024 для Krita, Photoshop, Blender, OneNote и других программ Windows Ink."
        : "Абсолютный курсор и левая кнопка мыши. Давление не передаётся; подходит для старых программ.";

    public int RotationIndex
    {
        get => Math.Clamp(Settings.Area.Rotation / 90, 0, 3);
        set
        {
            int normalized = Math.Clamp(value, 0, 3) * 90;
            if (Settings.Area.Rotation != normalized)
                Settings.Area.Rotation = normalized;
            OnPropertyChanged();
        }
    }

    public string RateText => $"{_telemetry.ReportRate:0} Гц";
    public string UptimeText
    {
        get
        {
            if (_telemetry.State is EngineState.Stopped or EngineState.Simulating)
                return "—";
            var t = TimeSpan.FromMilliseconds(_telemetry.UptimeMs);
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        }
    }

    public string ContactText => _telemetry.InContact ? "КАСАНИЕ" : _telemetry.InRange ? "В ЗОНЕ" : "В ВОЗДУХЕ";
    public Brush ContactBrush => _telemetry.InContact ? Res.Brush("#4DE0C1") : _telemetry.InRange ? Res.Brush("#8A7CFF") : Res.Brush("#647089");
    public double LivePressurePercent => Math.Clamp(_telemetry.Pressure / 1024.0 * 100.0, 0, 100);
    public string LivePressureText => $"{LivePressurePercent:0} %";
    public string LiveCoordinatesText => $"X {_telemetry.ScreenX}   ·   Y {_telemetry.ScreenY}";
    public string LiveRawCoordinatesText => $"X {_telemetry.RawX}   ·   Y {_telemetry.RawY}";
    public string LiveRawPressureText => _telemetry.RawPressure == 0 && _telemetry.RawX == 0 && _telemetry.RawY == 0
        ? "—"
        : $"{_telemetry.RawPressure}  →  Z {_telemetry.RawZ}  ·  status 0x{_telemetry.RawStatus:X2}";
    public string LastRawHex => string.IsNullOrEmpty(_telemetry.LastRawHex) ? "Ожидание отчётов HID…" : _telemetry.LastRawHex;
    public string TopKeyText => _telemetry.TopKeyPressed && _telemetry.TopKeyIndex >= 0
        ? $"{_telemetry.TopKeyIndex + 1}: {Settings.TopKeys[_telemetry.TopKeyIndex].Name}"
        : "—";
    public string HardwareButtonsText => _telemetry.TabletButtons == 0 ? "—" : FormatMaskNames(_telemetry.TabletButtons, TabletButtons.Select(b => b.Name).ToArray());
    public string PenButtonsText => _telemetry.PenButtons switch { 1 => "ближняя", 2 => "дальняя", 3 => "обе", _ => "—" };

    // ───────────────────────── калибровка и запись для диагностики ─────────────────────────

    public bool IsCapturingPeak => _isCapturingPeak;
    public string PeakCaptureButtonText => _isCapturingPeak ? "Идёт захват…" : "Захватить сильное нажатие";
    public string PeakCaptureStatus
    {
        get => _peakCaptureStatus;
        private set
        {
            if (_peakCaptureStatus == value)
                return;
            _peakCaptureStatus = value;
            OnPropertyChanged();
        }
    }

    public bool IsCapturingRaw => _isCapturingRaw;
    public string RawCaptureButtonText => _isCapturingRaw ? "Остановить и сохранить" : "Записать 12 секунд HID";
    public string RawCaptureStatus
    {
        get => _rawCaptureStatus;
        private set
        {
            if (_rawCaptureStatus == value)
                return;
            _rawCaptureStatus = value;
            OnPropertyChanged();
        }
    }

    public string TotalReportsText => _telemetry.TotalReports.ToString("N0");
    public string DuplicateReportsText => _telemetry.DuplicateReports.ToString("N0");
    public string InvalidReportsText => _telemetry.InvalidReports.ToString("N0");
    public string TimeoutReleasesText => _telemetry.TimeoutReleases.ToString("N0");
    public string ReconnectsText => _telemetry.Reconnects.ToString("N0");
    public string ReadErrorsText => _telemetry.ReadErrors.ToString("N0");

    private static string FormatMaskNames(int mask, string[] names)
    {
        var list = new List<string>();
        for (int i = 0; i < names.Length; i++)
            if ((mask & (1 << i)) != 0)
                list.Add(names[i]);
        return list.Count == 0 ? "—" : string.Join(" · ", list);
    }

    // ───────────────────────── настройки ─────────────────────────

    private void AttachSettings(AppSettings s)
    {
        s.PropertyChanged += OnSettingsChanged;
        s.Area.PropertyChanged += OnSettingsChanged;
        s.Pressure.PropertyChanged += OnSettingsChanged;
        s.Output.PropertyChanged += OnSettingsChanged;
        foreach (var b in s.TabletButtons) b.PropertyChanged += OnSettingsChanged;
        foreach (var b in s.TopKeys) b.PropertyChanged += OnSettingsChanged;
    }

    private void DetachSettings(AppSettings s)
    {
        s.PropertyChanged -= OnSettingsChanged;
        s.Area.PropertyChanged -= OnSettingsChanged;
        s.Pressure.PropertyChanged -= OnSettingsChanged;
        s.Output.PropertyChanged -= OnSettingsChanged;
        foreach (var b in s.TabletButtons) b.PropertyChanged -= OnSettingsChanged;
        foreach (var b in s.TopKeys) b.PropertyChanged -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        _settingsDirty = true;
        string? name = e.PropertyName;
        if (name == nameof(OutputSettings.Mode) || name == nameof(AppSettings.Output))
        {
            OnPropertyChanged(nameof(IsPenMode));
            OnPropertyChanged(nameof(IsMouseMode));
            OnPropertyChanged(nameof(ModeTitle));
            OnPropertyChanged(nameof(ModeDescription));
        }
        if (name == nameof(AreaSettings.Rotation))
            OnPropertyChanged(nameof(RotationIndex));
        if (_suppressSettingsSideEffects)
            return;
        if (ReferenceEquals(sender, Settings.Output))
        {
            if (name == nameof(OutputSettings.WriteLogFile))
                _log.SetFileEnabled(Settings.Output.WriteLogFile);
            if (name == nameof(OutputSettings.StartWithWindows))
            {
                if (!AutoStartService.SetEnabled(Settings.Output.StartWithWindows))
                {
                    _log.Warn("Не удалось изменить автозагрузку в реестре текущего пользователя.");
                    _suppressSettingsSideEffects = true;
                    Settings.Output.StartWithWindows = !Settings.Output.StartWithWindows;
                    _suppressSettingsSideEffects = false;
                    MessageBox.Show("Не удалось изменить автозагрузку. Проверьте права на ветку HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run.",
                        AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    _log.Info(Settings.Output.StartWithWindows ? "Автозагрузка включена." : "Автозагрузка выключена.");
                }
            }
        }
        if (sender is ButtonBinding && name == nameof(ButtonBinding.Action))
            _settingsDirty = true;
    }

    private void SaveAndApplySettings()
    {
        _settingsDirty = false;
        try
        {
            var snapshot = Settings.Clone();
            Engine.UpdateSettings(snapshot);
            SettingsStore.Save(_settingsPath, Settings);
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось сохранить настройки: " + ex.Message);
        }
    }

    private void ReplaceSettings(AppSettings fresh)
    {
        DetachSettings(Settings);
        _suppressSettingsSideEffects = true;
        Settings = fresh;
        AttachSettings(Settings);
        AutoStartService.SetEnabled(Settings.Output.StartWithWindows);
        _suppressSettingsSideEffects = false;
        _log.SetFileEnabled(Settings.Output.WriteLogFile);
        OnPropertyChanged(nameof(IsPenMode));
        OnPropertyChanged(nameof(IsMouseMode));
        OnPropertyChanged(nameof(ModeTitle));
        OnPropertyChanged(nameof(ModeDescription));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        SaveAndApplySettings();
    }

    private void SetMode(object? parameter)
    {
        string s = parameter?.ToString() ?? "";
        OutputMode mode = s.Contains("mouse", StringComparison.OrdinalIgnoreCase) ? OutputMode.Mouse : OutputMode.PenInk;
        if (Settings.Output.Mode == mode)
            return;
        Settings.Output.Mode = mode;
        _log.Info($"Выбран режим вывода: {(mode == OutputMode.PenInk ? "Windows Ink (перо)" : "Мышь")}.");
        SaveAndApplySettings();
    }

    private void ResetSettings()
    {
        if (MessageBox.Show("Вернуть все настройки драйвера к значениям по умолчанию?\nПривязки кнопок, кривая давления и область будут сброшены.",
                AppTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        ReplaceSettings(AppSettings.CreateDefault());
        _log.Info("Настройки сброшены к значениям по умолчанию.");
    }

    private void ExportSettings()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт настроек T605 Studio",
            Filter = "Настройки T605 (*.json)|*.json|Все файлы (*.*)|*.*",
            FileName = "t605-settings.json"
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            SettingsStore.Save(dialog.FileName, Settings);
            _log.Info("Настройки экспортированы: " + dialog.FileName);
            MessageBox.Show("Настройки сохранены в файл.", AppTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось экспортировать настройки: " + ex.Message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportSettings()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт настроек T605 Studio",
            Filter = "Настройки T605 (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            AppSettings imported = SettingsStore.LoadFromText(File.ReadAllText(dialog.FileName));
            ReplaceSettings(imported);
            _log.Info("Настройки импортированы: " + dialog.FileName);
            MessageBox.Show("Настройки загружены и применены.", AppTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Файл настроек не подходит: " + ex.Message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ───────────────────────── запуск и вывод ─────────────────────────

    private void StartEngine()
    {
        SaveAndApplySettings();
        bool started = Engine.Start();
        if (started)
        {
            _log.Info("Фоновый драйвер запущен из интерфейса.");
        }
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsNotRunning));
        OnPropertyChanged(nameof(StartButtonText));
        RunDemoCommand.RaiseCanExecuteChanged();
    }

    private void ToggleEngine()
    {
        if (IsRunning)
        {
            StopEngine();
        }
        else
        {
            StartEngine();
        }
    }

    public void StopEngine()
    {
        Engine.Stop();
        _log.Info("Драйвер остановлен пользователем.");
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsNotRunning));
        OnPropertyChanged(nameof(StartButtonText));
        RunDemoCommand.RaiseCanExecuteChanged();
    }

    private void OnEngineUpdated(TelemetrySnapshot snapshot)
    {
        _pendingTelemetry = snapshot;
        if (Interlocked.Exchange(ref _telemetryQueued, 1) != 0)
            return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;
        dispatcher.BeginInvoke(new Action(DrainTelemetry), DispatcherPriority.Render);
    }

    private void DrainTelemetry()
    {
        Interlocked.Exchange(ref _telemetryQueued, 0);
        var snapshot = _pendingTelemetry;
        if (snapshot == null)
            return;
        ApplyTelemetry(snapshot);
    }

    private void ApplyTelemetry(TelemetrySnapshot snapshot)
    {
        _telemetry = snapshot;
        if (_isCapturingPeak && snapshot.State == EngineState.Connected && snapshot.InContact && snapshot.RawZ > 0)
            _peakCaptureZs.Add(snapshot.RawZ);
        OnPropertyChanged(nameof(Telemetry));
        OnPropertyChanged(nameof(EngineState));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ActiveDeviceName));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(RateText));
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(ContactText));
        OnPropertyChanged(nameof(ContactBrush));
        OnPropertyChanged(nameof(LivePressurePercent));
        OnPropertyChanged(nameof(LivePressureText));
        OnPropertyChanged(nameof(LiveCoordinatesText));
        OnPropertyChanged(nameof(LiveRawCoordinatesText));
        OnPropertyChanged(nameof(LiveRawPressureText));
        OnPropertyChanged(nameof(LastRawHex));
        OnPropertyChanged(nameof(TopKeyText));
        OnPropertyChanged(nameof(HardwareButtonsText));
        OnPropertyChanged(nameof(PenButtonsText));
        OnPropertyChanged(nameof(TotalReportsText));
        OnPropertyChanged(nameof(DuplicateReportsText));
        OnPropertyChanged(nameof(InvalidReportsText));
        OnPropertyChanged(nameof(TimeoutReleasesText));
        OnPropertyChanged(nameof(ReconnectsText));
        OnPropertyChanged(nameof(ReadErrorsText));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsNotRunning));
        OnPropertyChanged(nameof(StartButtonText));
        RunDemoCommand.RaiseCanExecuteChanged();
        TelemetryRendered?.Invoke(snapshot);
    }

    private void OnEngineModeChanged(OutputMode mode)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;
        dispatcher.BeginInvoke(() =>
        {
            if (Settings.Output.Mode != mode)
                Settings.Output.Mode = mode;
            OnPropertyChanged(nameof(IsPenMode));
            OnPropertyChanged(nameof(IsMouseMode));
            OnPropertyChanged(nameof(ModeTitle));
            OnPropertyChanged(nameof(ModeDescription));
        });
    }

    // ───────────────────────── журнал, мониторы, демо ─────────────────────────

    private void OnLogLine(string line)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;
        if (dispatcher.CheckAccess())
            AddLogLine(line);
        else
            dispatcher.BeginInvoke(() => AddLogLine(line), DispatcherPriority.Background);
    }

    private void AddLogLine(string line)
    {
        LogLines.Add(line);
        while (LogLines.Count > 300)
            LogLines.RemoveAt(0);
    }

    private void RefreshMonitors()
    {
        var list = new List<MonitorOption> { new("", "Основной экран · автоматически") };
        foreach (var screen in ScreenService.GetScreens())
            list.Add(new MonitorOption(screen.DeviceName, screen.DisplayName));
        Monitors = list;
        if (!string.IsNullOrEmpty(Settings.Area.MonitorDeviceName) && list.All(m => m.DeviceName != Settings.Area.MonitorDeviceName))
        {
            // Монитор отключён — возвращаем автоматический выбор основного.
            _suppressSettingsSideEffects = true;
            Settings.Area.MonitorDeviceName = "";
            _suppressSettingsSideEffects = false;
        }
    }

    private async Task RunDemoAsync()
    {
        if (IsDemoRunning)
            return;
        IsDemoRunning = true;
        _demoCts = new CancellationTokenSource();
        _log.Info("Запущен демонстрационный штрих (только предпросмотр, без ввода в систему).");
        try
        {
            var settings = Settings.Clone();
            var screen = ScreenService.Resolve(settings.Area, ScreenService.GetScreens());
            var token = _demoCts.Token;
            await Task.Run(() => DemoStrokeRunner.Run(settings, screen, preview =>
            {
                _pendingTelemetry = preview.Telemetry;
                if (Interlocked.Exchange(ref _telemetryQueued, 1) == 0)
                {
                    Application.Current?.Dispatcher.BeginInvoke(new Action(DrainTelemetry), DispatcherPriority.Render);
                }
            }, inject: false, token), token);
            _log.Info("Демонстрационный штрих завершён.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Error("Ошибка демо-штриха: " + ex.Message);
        }
        finally
        {
            IsDemoRunning = false;
            _demoCts?.Dispose();
            _demoCts = null;
            if (Engine.IsRunning)
            {
                // Возвращаем на экран актуальное состояние фонового драйвера.
                ApplyTelemetry(Engine.Current);
            }
            else
            {
                var snapshot = Engine.Current;
                ApplyTelemetry(new TelemetrySnapshot
                {
                    State = EngineState.Stopped,
                    StateText = "Остановлен",
                    Detail = "Демо завершено. Запустите драйвер для работы с планшетом.",
                    Mode = Settings.Output.Mode,
                    DeviceName = snapshot.DeviceName,
                    TotalReports = snapshot.TotalReports,
                    DuplicateReports = snapshot.DuplicateReports,
                    InvalidReports = snapshot.InvalidReports,
                    TimeoutReleases = snapshot.TimeoutReleases,
                    Reconnects = snapshot.Reconnects,
                    ReadErrors = snapshot.ReadErrors
                });
            }
        }
    }

    public void StartPreviewDemo() => _ = RunDemoAsync();

    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            Process.Start(new ProcessStartInfo { FileName = _logsDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn("Не удалось открыть папку журналов: " + ex.Message);
        }
    }

    private void CopyDiagnostics()
    {
        var t = _telemetry;
        string text =
            $"T605 Studio {VersionText}\n" +
            $"ОС: {Environment.OSVersion.VersionString} ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})\n" +
            $"Устройство: {DeviceHeadline}, {DeviceSubline}, прошивка {DeviceSubline}\n" +
            $"Состояние: {t.StateText} — {t.Detail}\n" +
            $"Ошибка: {t.LastError ?? "нет"}\n" +
            $"Режим: {t.Mode}\n" +
            $"Пакетов: {t.TotalReports}, дублей: {t.DuplicateReports}, ошибок формата: {t.InvalidReports}, " +
            $"таймаут-отпусканий: {t.TimeoutReleases}, переподключений: {t.Reconnects}, ошибок чтения: {t.ReadErrors}\n" +
            $"Последний отчёт: {t.LastRawHex}\n" +
            $"Настройки: {SettingsStore.ToJson(Settings)}";
        try
        {
            Clipboard.SetText(text);
            _log.Info("Диагностика скопирована в буфер обмена.");
        }
        catch (Exception ex)
        {
            _log.Warn("Не удалось скопировать диагностику: " + ex.Message);
        }
    }

    private void BeginPeakPressureCapture()
    {
        if (_isCapturingPeak)
            return;
        if (!IsRunning || !IsConnected || _telemetry.IsSimulated)
        {
            PeakCaptureStatus = "Сначала запустите драйвер и дождитесь подключения планшета.";
            return;
        }

        _peakCaptureZs.Clear();
        _isCapturingPeak = true;
        PeakCaptureStatus = "Нажмите перо к планшету сильнее и держите около 3 секунд…";
        OnPropertyChanged(nameof(IsCapturingPeak));
        OnPropertyChanged(nameof(PeakCaptureButtonText));

        _peakCaptureTimer?.Stop();
        _peakCaptureTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(3) };
        _peakCaptureTimer.Tick += (_, _) => FinishPeakPressureCapture();
        _peakCaptureTimer.Start();
    }

    private void FinishPeakPressureCapture()
    {
        if (!_isCapturingPeak)
            return;
        _peakCaptureTimer?.Stop();
        _isCapturingPeak = false;
        OnPropertyChanged(nameof(IsCapturingPeak));
        OnPropertyChanged(nameof(PeakCaptureButtonText));

        int samples = _peakCaptureZs.Count;
        if (samples < 3)
        {
            PeakCaptureStatus = "Недостаточно данных: коснитесь пера сильнее и удерживайте на планшете 3 секунды.";
            return;
        }

        // Берём среднее самых сильных 10 % отсчётов: одиночный шумовой выброс
        // не должен делать шкалу чрезмерно чувствительной.
        var strongest = _peakCaptureZs.OrderByDescending(z => z).Take(Math.Max(3, samples / 10)).ToArray();
        int zPeak = (int)Math.Round(strongest.Average());
        var p = Settings.Pressure;
        int rawMin = p.RawPressureMax - zPeak;
        if (zPeak < p.ContactThreshold + 80)
        {
            PeakCaptureStatus = $"Слишком слабое нажатие (пик Z {zPeak}, нужно хотя бы {p.ContactThreshold + 80}). Прижмите перо сильнее и повторите.";
            return;
        }
        int minAllowed = p.ContactThreshold + 40;
        int maxAllowed = Math.Min(1350, p.RawPressureMax - p.ContactThreshold - 32);
        int calibrated = Math.Clamp(rawMin, minAllowed, Math.Max(minAllowed, maxAllowed));
        p.PressureMinRaw = calibrated;
        SaveAndApplySettings();
        PeakCaptureStatus = $"Готово: пик Z {zPeak} → «Сырое значение для 100 %» = {calibrated}. Шкала подстроена под ваше нажатие.";
        _log.Info($"Автокалибровка давления: пик Z={zPeak} по {samples} отсчётам, PressureMinRaw={calibrated}.");
    }

    private void ToggleRawCapture()
    {
        if (_isCapturingRaw)
        {
            FinishRawCapture();
            return;
        }
        if (!IsRunning || !IsConnected)
        {
            RawCaptureStatus = "Сначала запустите драйвер и дождитесь подключения планшета.";
            return;
        }

        string? path = Engine.StartPenCapture();
        if (path == null)
        {
            RawCaptureStatus = "Не удалось начать запись.";
            return;
        }
        _isCapturingRaw = true;
        RawCaptureStatus = "● Идёт запись 12 секунд. Рисуйте пером/нажимайте кнопки, затем запись остановится сама.";
        OnPropertyChanged(nameof(IsCapturingRaw));
        OnPropertyChanged(nameof(RawCaptureButtonText));
        _rawCaptureTimer?.Stop();
        _rawCaptureTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(12) };
        _rawCaptureTimer.Tick += (_, _) => FinishRawCapture();
        _rawCaptureTimer.Start();
        _log.Info("Начата запись сырых HID-отчётов: " + path);
    }

    private void FinishRawCapture()
    {
        if (!_isCapturingRaw)
            return;
        _rawCaptureTimer?.Stop();
        _isCapturingRaw = false;
        string? path = Engine.StopPenCapture();
        RawCaptureStatus = path != null ? "Сохранено: " + path : "Файл записи не создан.";
        OnPropertyChanged(nameof(IsCapturingRaw));
        OnPropertyChanged(nameof(RawCaptureButtonText));
        _log.Info("Запись сырых HID-отчётов сохранена: " + (path ?? "нет файла"));
    }

    public void OnWindowClosing()
    {
        try { _demoCts?.Cancel(); } catch { }
        _peakCaptureTimer?.Stop();
        if (_isCapturingPeak)
        {
            _isCapturingPeak = false;
            PeakCaptureStatus = "Захват отменён.";
        }
        if (_isCapturingRaw)
            FinishRawCapture();
        SaveAndApplySettings();
        Engine.Stop();
    }

    public void Shutdown()
    {
        _settingsTimer.Stop();
        OnWindowClosing();
        Engine.Dispose();
        _log.LineWritten -= OnLogLine;
    }
}

internal static class Res
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new();

    public static Brush Brush(string hex)
    {
        if (Cache.TryGetValue(hex, out var b))
            return b;
        var color = (Color)ColorConverter.ConvertFromString(hex);
        b = new SolidColorBrush(color);
        b.Freeze();
        Cache[hex] = b;
        return b;
    }
}
