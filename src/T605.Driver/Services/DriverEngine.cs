using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using T605.Core;
using T605.Driver.Hid;
using T605.Driver.Input;
using T605.Driver.Native;

namespace T605.Driver.Services;

/// <summary>
/// Фоновый движок: HID-сессия, автопереподключение, конвейер пера, маршрутизация
/// кнопок и публикация телеметрии. Ни один вызов Win32-ввода не происходит в UI-потоке.
/// </summary>
public sealed class DriverEngine : IDisposable
{
    private const int SourceHardwareBase = 100;
    private const int SourceTopBase = 200;
    private const int SourceSide1 = 300;
    private const int SourceSide2 = 301;

    private readonly DriverLog _log;
    private readonly object _lifecycle = new();
    private readonly object _captureLock = new();
    private readonly List<string> _captureLines = new();
    private string? _captureFilePath;
    private volatile bool _rawCaptureActive;
    private Thread? _thread;
    private CancellationTokenSource? _cts;

    private volatile AppSettings _settings;
    private int _settingsVersion;

    // Поля ниже принадлежат только рабочему потоку.
    private InputInjector? _injector;
    private ActionRouter? _router;
    private PenPipeline _pipeline = new();
    private OutputMode _mode;
    private OutputMode _requestedMode;
    private ShortcutKind? _pendingModeRequest;
    private Stopwatch _uptime = new();
    private IReadOnlyList<ScreenInfo> _screens = [];
    private long _lastScreenRefreshMs = long.MinValue;
    private long _lastReportMs;
    private long _lastPublishMs;
    private long _rateWindowStart;
    private long _rateWindowCount;
    private double _reportRate;
    private long _totalReports;
    private long _duplicateReports;
    private long _invalidReports;
    private long _timeoutReleases;
    private long _reconnects;
    private long _readErrors;
    private bool _everConnected;
    private EngineState _state = EngineState.Stopped;
    private string _stateText = "Остановлен";
    private string _detail = "";
    private string? _lastError;
    private string _deviceName = "T501 2024 / T605 (08F2:6811)";
    private string _devicePath = "";
    private string _lastRawHex = "";
    private byte _lastRawStatus;
    private bool _mousePenDown;
    private bool _topWasPressed;
    private int _topPressedIndex = -1;
    private bool _prevSide1;
    private bool _prevSide2;
    private readonly PenButtonStabilizer _penButtonStabilizer = new();
    private readonly bool[] _hardwarePressed = new bool[AppSettings.TabletButtonCount];

    public event Action<TelemetrySnapshot>? Updated;

    /// <summary>Аппаратная кнопка сменила режим пера/мыши. UI сохраняет новое значение.</summary>
    public event Action<OutputMode>? ModeChanged;

    public TelemetrySnapshot Current { get; private set; } = new();
    public bool IsRunning => _thread is { IsAlive: true };
    public DriverLog Log => _log;
    public bool RawCaptureActive => _rawCaptureActive;

    /// <summary>Начинает запись всех сырых HID-пакетов в CSV для диагностики пера.</summary>
    public string? StartPenCapture()
    {
        lock (_captureLock)
        {
            if (_rawCaptureActive)
                return _captureFilePath;
            string dir = _log.LogsDirectory;
            Directory.CreateDirectory(dir);
            _captureFilePath = Path.Combine(dir, $"pen-capture-{DateTime.Now:yyyyMMdd-HHmmss-fff}.csv");
            _captureLines.Clear();
            _captureLines.Add("time_ms,valid,raw_x,raw_y,raw_pressure,raw_z,raw_status,out_pressure,in_contact,in_range,duplicate,raw_pen_button,raw_aux_keys,raw_hex");
            _rawCaptureActive = true;
            return _captureFilePath;
        }
    }

    /// <summary>Останавливает запись и сохраняет CSV. Возвращает путь к файлу.</summary>
    public string? StopPenCapture()
    {
        lock (_captureLock)
        {
            if (!_rawCaptureActive && _captureFilePath == null)
                return null;
            _rawCaptureActive = false;
            string? path = _captureFilePath;
            try
            {
                if (path != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllLines(path, _captureLines, new UTF8Encoding(true));
                }
            }
            catch
            {
                // Диагностическая запись не должна ломать ввод.
            }
            return path;
        }
    }

    private void AppendCapture(long nowMs, byte[] bytes, RawReport? raw, ProcessedPointer? processed)
    {
        if (!_rawCaptureActive)
            return;
        lock (_captureLock)
        {
            if (!_rawCaptureActive)
                return;
            if (_captureLines.Count > 60000)
                return;
            string hex = Convert.ToHexString(bytes);
            if (raw is RawReport r && processed != null)
            {
                _captureLines.Add(FormattableString.Invariant(
                    $"{nowMs},1,{r.X},{r.Y},{r.RawPressure},{processed.RawZ},{r.Status},{processed.Pressure},{(processed.InContact ? 1 : 0)},{(processed.InRange ? 1 : 0)},{(processed.Duplicate ? 1 : 0)},{r.PenButtonRaw},{r.AuxKeysRaw},{hex}"));
            }
            else
            {
                _captureLines.Add(FormattableString.Invariant($"{nowMs},0,0,0,0,0,0,0,0,0,0,0,0,{hex}"));
            }
        }
    }

    public DriverEngine(DriverLog log, AppSettings initialSettings)
    {
        _log = log;
        _settings = initialSettings.Clone();
        _requestedMode = _settings.Output.Mode;
        _mode = _requestedMode;
        Current = BuildSnapshot();
    }

    public void UpdateSettings(AppSettings snapshot)
    {
        // snapshot создаётся и больше не изменяется UI-потоком.
        _settings = snapshot;
        Interlocked.Increment(ref _settingsVersion);
    }

    public bool Start()
    {
        lock (_lifecycle)
        {
            if (_thread is { IsAlive: true })
                return false;
            ResetWorkerCounters();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _thread = new Thread(() => Run(token))
            {
                IsBackground = true,
                Name = "T605 HID Driver",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
            return true;
        }
    }

    public void Stop()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        lock (_lifecycle)
        {
            thread = _thread;
            cts = _cts;
            if (thread == null)
                return;
            try { cts?.Cancel(); } catch { }
        }

        if (Thread.CurrentThread != thread)
            thread.Join(3000);
        lock (_lifecycle)
        {
            if (_thread == thread && thread is not { IsAlive: true })
            {
                _thread = null;
                _cts?.Dispose();
                _cts = null;
            }
        }
    }

    private void ResetWorkerCounters()
    {
        _totalReports = _duplicateReports = _invalidReports = 0;
        _timeoutReleases = _reconnects = _readErrors = 0;
        _reportRate = 0;
        _rateWindowCount = 0;
        _lastReportMs = 0;
        _lastRawHex = "";
        _lastRawStatus = 0;
        _lastError = null;
        _everConnected = false;
    }

    private void Run(CancellationToken ct)
    {
        InputNative.timeBeginPeriod(1);
        _uptime.Restart();
        _rateWindowStart = 0;
        _lastScreenRefreshMs = long.MinValue;
        _appliedVersion = Volatile.Read(ref _settingsVersion);
        var initial = _settings;
        _mode = initial.Output.Mode;
        _requestedMode = _mode;
        _log.Info($"Драйвер запущен. Поток {Environment.CurrentManagedThreadId}, режим {_mode}.");
        try
        {
            _pipeline = new PenPipeline();
            try
            {
                _injector = new InputInjector(_mode);
            }
            catch (Exception ex) when (_mode == OutputMode.PenInk)
            {
                _lastError = "Windows Ink недоступен: " + ex.Message;
                _log.Warn(_lastError + " Переключаюсь на резервный режим мыши.");
                _mode = OutputMode.Mouse;
                _requestedMode = OutputMode.Mouse;
                _injector = new InputInjector(OutputMode.Mouse);
                ModeChanged?.Invoke(OutputMode.Mouse);
            }
            _router = new ActionRouter(_injector, kind => _pendingModeRequest = kind);
            RefreshScreens(true);
            _uptime.Restart();
            _rateWindowStart = 0;
            _log.Info("Ввод инициализирован. Ожидание планшета 08F2:6811…");
            MainLoop(ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Error("Критическая ошибка драйвера: " + ex);
            _lastError = ex.Message;
            _state = EngineState.Stopped;
            _stateText = "Ошибка драйвера";
            _detail = ex.Message;
        }
        finally
        {
            try { _router?.ReleaseAll(); } catch { }
            try { if (_mousePenDown) _injector?.SendMouseButton(true, false, false, false); } catch { }
            try { _injector?.Dispose(); } catch { }
            try { StopPenCapture(); } catch { }
            _injector = null;
            _router = null;
            _mousePenDown = false;
            _state = EngineState.Stopped;
            _stateText = "Остановлен";
            _detail = "";
            _log.Info("Драйвер остановлен, все нажатия отпущены.");
            Publish(force: true);
            InputNative.timeEndPeriod(1);
        }
    }

    private int _appliedVersion = -1;
    private double _appliedGamma;

    public double CurrentReportedGammaForTest() => _appliedGamma;

    private void MainLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int version = Volatile.Read(ref _settingsVersion);
            if (version != _appliedVersion)
            {
                ApplySettings(_settings);
                _appliedVersion = version;
            }
            ApplyModeRequestIfPending();
            RefreshScreens(false);

            IReadOnlyList<HidInterfaceInfo> interfaces;
            try
            {
                interfaces = HidDiscovery.EnumerateTarget();
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                SetState(EngineState.Searching, "Ожидание планшета…", "Не удалось перечислить HID-устройства: " + ex.Message);
                Delay(800, ct);
                continue;
            }

            if (interfaces.Count == 0)
            {
                SetState(EngineState.Searching, "Планшет не найден", "Подключите планшет USB-кабелем. Драйвер сам обнаружит его.");
                Delay(550, ct);
                continue;
            }

            SetState(EngineState.Initializing, "Инициализация планшета", "Переключаю T501 в полноэкранный режим…");
            HidTabletDevice device;
            try
            {
                device = HidTabletDevice.Open(interfaces, msg => _log.Info(msg), fullHandshake: true);
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _log.Error("Открытие планшета не удалось: " + ex.Message);
                SetState(EngineState.Reconnecting, "Повторное подключение", ex.Message);
                Delay(800, ct);
                continue;
            }

            using (device)
            {
                if (_everConnected)
                {
                    _reconnects++;
                    _log.Info("Соединение с планшетом восстановлено.");
                }
                else
                {
                    _everConnected = true;
                    _log.Info($"Планшет найден: {device.ProductName}");
                }
                _deviceName = device.ProductName;
                _devicePath = device.DataInterface.Path;
                _lastReportMs = _uptime.ElapsedMilliseconds;
                _pipeline.Reset();
                ClearPhysicalStates(sendReleases: true);
                SetState(EngineState.Connected, "Планшет подключён",
                    $"08F2:6811 · {(device.DataInterface.VersionNumber == 0x2024 ? "T501 2024" : "T501/T605")} · {ModeName(_mode)}");
                _log.Info($"Сессия открыта. Режим вывода: {ModeName(_mode)}.");
                RunSession(device, ct);
            }

            if (ct.IsCancellationRequested)
                break;
            ForcePointerRelease("сессия HID завершена");
            ClearPhysicalStates(sendReleases: true);
            _log.Warn("Сессия HID закрыта, пойдёт переподключение.");
            Delay(260, ct);
        }
    }

    private void RunSession(HidTabletDevice device, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int version = Volatile.Read(ref _settingsVersion);
            if (version != _appliedVersion)
            {
                ApplySettings(_settings);
                _appliedVersion = version;
            }
            ApplyModeRequestIfPending();
            RefreshScreens(false);

            long now = _uptime.ElapsedMilliseconds;
            bool got;
            byte[] bytes;
            try
            {
                got = device.TryRead(35, out bytes);
            }
            catch (HidReadException ex)
            {
                _lastError = ex.Message;
                _readErrors++;
                _log.Warn($"Чтение HID прервано (код {ex.NativeError}): {ex.Message}");
                break;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _readErrors++;
                _log.Error("Неожиданная ошибка чтения HID: " + ex.Message);
                break;
            }

            if (!got)
            {
                now = _uptime.ElapsedMilliseconds;
                bool pointerActive = _pipeline.Last.InRange || _pipeline.Last.InContact;
                bool topActive = _topWasPressed;
                bool sideActive = _prevSide1 || _prevSide2;
                bool hardwareActive = false;
                for (int i = 0; i < _hardwarePressed.Length; i++)
                    hardwareActive |= _hardwarePressed[i];
                if ((pointerActive || topActive || sideActive || hardwareActive) &&
                    now - _lastReportMs >= Math.Max(30, _settings.Pressure.ReportTimeoutMs))
                {
                    // Это не разрыв USB: просто тишина в канале пера. Мягко отпускаем
                    // перо и клавиши, соединение и HID-дескриптор продолжают жить.
                    ForcePointerRelease("таймаут потока отчётов");
                    ClearPhysicalStates(sendReleases: true);
                    _timeoutReleases++;
                    _log.Info("Тишина в HID-канале: перо и кнопки отпущены (соединение сохранено).");
                    Publish(force: true);
                }
                continue;
            }

            now = _uptime.ElapsedMilliseconds;
            _lastReportMs = now;
            _totalReports++;
            _rateWindowCount++;
            if (now - _rateWindowStart >= 500)
            {
                _reportRate = _rateWindowCount * 1000.0 / Math.Max(1, now - _rateWindowStart);
                _rateWindowCount = 0;
                _rateWindowStart = now;
            }

            _lastRawHex = FormatHex(bytes);
            if (!T501Protocol.TryParse(bytes, out var raw))
            {
                _invalidReports++;
                AppendCapture(now, bytes, null, null);
                Publish();
                continue;
            }

            _lastRawStatus = raw.Status;
            var settings = _settings;
            var processed = _pipeline.Process(raw, now, settings, CurrentScreen(settings));
            AppendCapture(now, bytes, raw, processed);
            if (processed.Duplicate)
            {
                _duplicateReports++;
                // Даже дубликат мог нести новое состояние служебных клавиш.
                if (processed.Event == PenEventKind.None)
                {
                    ApplyButtons(processed, settings, now);
                    Publish();
                    continue;
                }
            }

            InjectPointer(processed);
            ApplyButtons(processed, settings, now);
            Publish();
        }
    }

    private ScreenInfo CurrentScreen(AppSettings settings) => ScreenService.Resolve(settings.Area, _screens);

    private void RefreshScreens(bool force)
    {
        long now = _uptime.ElapsedMilliseconds;
        if (!force && now - _lastScreenRefreshMs < 1000)
            return;
        _lastScreenRefreshMs = now;
        var screens = ScreenService.GetScreens();
        if (screens.Count > 0 || _screens.Count == 0)
            _screens = screens;
    }

    private void ApplySettings(AppSettings settings)
    {
        _appliedGamma = settings.Pressure.Gamma;
        // Сначала освобождаем действия, чьи привязки изменились.
        if (_router != null)
            _router.UpdateBindings(BuildBindings(settings));

        if (settings.Output.Mode != _requestedMode)
        {
            _requestedMode = settings.Output.Mode;
            SwitchMode(_requestedMode, notifyUi: false);
        }
        RefreshScreens(true);
    }

    private static Dictionary<int, string> BuildBindings(AppSettings settings)
    {
        var map = new Dictionary<int, string>(AppSettings.TabletButtonCount + AppSettings.TopKeyCount + 2);
        for (int i = 0; i < AppSettings.TabletButtonCount; i++)
            map[SourceHardwareBase + i] = settings.TabletButtons[i].Action;
        for (int i = 0; i < AppSettings.TopKeyCount; i++)
            map[SourceTopBase + i] = settings.TopKeys[i].Action;
        map[SourceSide1] = settings.PenButton1Action;
        map[SourceSide2] = settings.PenButton2Action;
        return map;
    }

    private void ApplyModeRequestIfPending()
    {
        if (_pendingModeRequest is not { } request)
            return;
        _pendingModeRequest = null;
        OutputMode? target = request switch
        {
            ShortcutKind.ModeToggle => _mode == OutputMode.PenInk ? OutputMode.Mouse : OutputMode.PenInk,
            ShortcutKind.ModeMouse => OutputMode.Mouse,
            ShortcutKind.ModePen => OutputMode.PenInk,
            _ => null
        };
        if (target.HasValue && target.Value != _mode)
        {
            SwitchMode(target.Value, notifyUi: true);
        }
    }

    private void SwitchMode(OutputMode target, bool notifyUi)
    {
        if (_injector == null)
            return;
        try
        {
            // Первым делом поднимаем перо/ЛКМ старого режима и отпускаем клавиши.
            ForcePointerRelease("смена режима");
            _router?.ReleaseAll();
            _injector.SetMode(target);
            _mode = target;
            _requestedMode = target;
            _pipeline.Reset();
            ClearPhysicalStates(sendReleases: false);
            _log.Info($"Режим вывода переключён: {ModeName(target)}.");
            if (notifyUi)
                ModeChanged?.Invoke(target);
            Publish(force: true);
        }
        catch (Exception ex)
        {
            if (target == OutputMode.PenInk)
            {
                _lastError = "Не удалось включить Windows Ink: " + ex.Message;
                _log.Error(_lastError + " Остаюсь в режиме мыши.");
                try
                {
                    _injector.SetMode(OutputMode.Mouse);
                    _mode = OutputMode.Mouse;
                    _requestedMode = OutputMode.Mouse;
                    _pipeline.Reset();
                    ClearPhysicalStates(sendReleases: false);
                    if (notifyUi)
                        ModeChanged?.Invoke(OutputMode.Mouse);
                    Publish(force: true);
                }
                catch (Exception inner)
                {
                    _lastError = inner.Message;
                    _log.Error("Резервный режим мыши тоже недоступен: " + inner.Message);
                }
            }
        }
    }

    private void InjectPointer(ProcessedPointer p)
    {
        if (_injector == null)
            return;
        if (_mode == OutputMode.PenInk)
        {
            _injector.InjectPen(p);
            return;
        }

        switch (p.Event)
        {
            case PenEventKind.Hover:
            case PenEventKind.Down:
            case PenEventKind.Move:
                _injector.SendMouseMoveAbsolute(p.ScreenX, p.ScreenY);
                if (p.Event == PenEventKind.Down)
                {
                    _injector.SendMouseButton(true, false, false, true);
                    _mousePenDown = true;
                }
                break;
            case PenEventKind.Up:
                _injector.SendMouseMoveAbsolute(p.ScreenX, p.ScreenY);
                if (_mousePenDown)
                {
                    _injector.SendMouseButton(true, false, false, false);
                    _mousePenDown = false;
                }
                break;
        }
        if (_mousePenDown != p.InContact)
        {
            _injector.SendMouseButton(true, false, false, p.InContact);
            _mousePenDown = p.InContact;
        }
    }

    private void ApplyButtons(ProcessedPointer p, AppSettings settings, long nowMs)
    {
        if (_router == null)
            return;

        // 12 аппаратных клавиш.
        for (int i = 0; i < AppSettings.TabletButtonCount; i++)
        {
            bool down = ((p.TabletButtons >> i) & 1) != 0;
            if (down != _hardwarePressed[i])
            {
                _hardwarePressed[i] = down;
                _router.SetButton(SourceHardwareBase + i, down, settings.TabletButtons[i].Action);
            }
        }

        // Верхняя сенсорная полоса: одновременно активна только одна позиция.
        bool topPressed = p.TopKeyPressed && p.TopKeyIndex >= 0 && p.TopKeyIndex < AppSettings.TopKeyCount;
        int topIndex = topPressed ? p.TopKeyIndex : -1;
        if (_topWasPressed && topIndex != _topPressedIndex)
        {
            _router.SetButton(SourceTopBase + _topPressedIndex, false, null);
            _topWasPressed = false;
            _topPressedIndex = -1;
        }
        if (topPressed && (!_topWasPressed || topIndex != _topPressedIndex))
        {
            _router.SetButton(SourceTopBase + topIndex, true, settings.TopKeys[topIndex].Action);
            _topWasPressed = true;
            _topPressedIndex = topIndex;
        }
        else if (p.InTopArea && !p.TopKeyPressed && !topPressed)
        {
            _topPressedIndex = -1;
        }

        // Две боковые кнопки пера. Сначала пропускаем сырую маску через антидребезг:
        // короткие «отпускания» и перескоки между кнопками не должны рвать действие.
        int stablePenButtons = _penButtonStabilizer.Filter(p.PenButtons, nowMs, settings.Pressure.PenButtonDebounceMs);
        bool side1 = (stablePenButtons & 1) != 0;
        bool side2 = (stablePenButtons & 2) != 0;
        if (side1 != _prevSide1)
        {
            _prevSide1 = side1;
            _router.SetButton(SourceSide1, side1, settings.PenButton1Action);
        }
        if (side2 != _prevSide2)
        {
            _prevSide2 = side2;
            _router.SetButton(SourceSide2, side2, settings.PenButton2Action);
        }
    }

    private void ForcePointerRelease(string reason)
    {
        if (_pipeline == null)
            return;
        if (!_pipeline.Last.InRange && !_pipeline.Last.InContact && !_mousePenDown)
            return;
        var oldMode = _mode;
        if (oldMode == OutputMode.Mouse && _mousePenDown && _injector != null)
        {
            try { _injector.SendMouseButton(true, false, false, false); } catch { }
            _mousePenDown = false;
        }
        var p = _pipeline.ForceRelease();
        if (oldMode == OutputMode.PenInk && p.Event == PenEventKind.Up)
        {
            try { _injector?.InjectPen(p); } catch { }
        }
    }

    /// <summary>Снимает все физические кнопки и очищает их предыдущее состояние.</summary>
    private void ClearPhysicalStates(bool sendReleases)
    {
        if (sendReleases && _router != null)
        {
            try { _router.ReleaseAll(); } catch { }
        }
        Array.Clear(_hardwarePressed);
        _prevSide1 = _prevSide2 = false;
        _topWasPressed = false;
        _topPressedIndex = -1;
        _penButtonStabilizer.Reset();
    }

    private void SetState(EngineState state, string text, string detail, string? error = null)
    {
        _state = state;
        _stateText = text;
        _detail = detail;
        _lastError = error;
        Publish(force: true);
    }

    private void Publish(bool force = false)
    {
        long now = _uptime.ElapsedMilliseconds;
        if (!force && now - _lastPublishMs < 30)
            return;
        _lastPublishMs = now;
        var snapshot = BuildSnapshot();
        Current = snapshot;
        try { Updated?.Invoke(snapshot); } catch { }
    }

    private TelemetrySnapshot BuildSnapshot()
    {
        var last = _pipeline.Last;
        return new TelemetrySnapshot
        {
            State = _state,
            StateText = _stateText,
            Detail = _detail,
            LastError = _lastError,
            Mode = _mode,
            DeviceName = _deviceName,
            DevicePath = _devicePath,
            TotalReports = _totalReports,
            DuplicateReports = _duplicateReports,
            InvalidReports = _invalidReports,
            TimeoutReleases = _timeoutReleases,
            Reconnects = _reconnects,
            ReadErrors = _readErrors,
            ReportRate = _reportRate,
            UptimeMs = _uptime.ElapsedMilliseconds,
            RawX = last.RawX,
            RawY = last.RawY,
            RawPressure = last.RawPressure,
            RawZ = last.RawZ,
            RawStatus = _lastRawStatus,
            Pressure = last.Pressure,
            ScreenX = last.ScreenX,
            ScreenY = last.ScreenY,
            InContact = last.InContact,
            InRange = last.InRange,
            InTopArea = last.InTopArea,
            // В телеметрию отдаём уже стабилизированное состояние, совпадающее с тем,
            // которое реально получает ActionRouter (без кратких ложных отпусканий).
            PenButtons = _penButtonStabilizer.Stable,
            TabletButtons = last.TabletButtons,
            TopKeyIndex = last.InTopArea ? last.TopKeyIndex : -1,
            TopKeyPressed = last.TopKeyPressed,
            LastRawHex = _lastRawHex
        };
    }

    private static string ModeName(OutputMode mode) => mode == OutputMode.PenInk ? "Windows Ink (перо)" : "Мышь (совместимость)";

    private static string FormatHex(byte[] bytes)
    {
        int n = Math.Min(bytes.Length, 20);
        string hex = Convert.ToHexString(bytes.AsSpan(0, n));
        var sb = new System.Text.StringBuilder(n * 3 + 4);
        for (int i = 0; i < hex.Length; i += 2)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(hex, i, 2);
        }
        if (bytes.Length > n) sb.Append(" …");
        return sb.ToString();
    }

    private static void Delay(int ms, CancellationToken ct)
    {
        if (ct.WaitHandle.WaitOne(ms))
            throw new OperationCanceledException(ct);
    }

    public void Dispose()
    {
        Stop();
    }
}
