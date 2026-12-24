using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace T605.Core;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public enum OutputMode
{
    PenInk = 0,
    Mouse = 1
}

public enum EngineState
{
    Stopped = 0,
    Searching = 1,
    Initializing = 2,
    Connected = 3,
    Reconnecting = 4,
    Simulating = 5
}

public sealed class AreaSettings : ObservableObject
{
    private int _left;
    private int _top;
    private int _right = 4095;
    private int _bottom = 4095;
    private bool _invertX;
    private bool _invertY;
    private bool _swapAxes;
    private int _rotation;
    private bool _keepAspectRatio;
    private double _activeAspect = 1.6;
    private string _monitorDeviceName = "";

    /// <summary>Левая граница активной области в сырых координатах устройства.</summary>
    public int Left { get => _left; set => Set(ref _left, value); }
    public int Top { get => _top; set => Set(ref _top, value); }
    public int Right { get => _right; set => Set(ref _right, value); }
    public int Bottom { get => _bottom; set => Set(ref _bottom, value); }
    public bool InvertX { get => _invertX; set => Set(ref _invertX, value); }
    public bool InvertY { get => _invertY; set => Set(ref _invertY, value); }
    public bool SwapAxes { get => _swapAxes; set => Set(ref _swapAxes, value); }

    /// <summary>0, 90, 180 или 270 градусов по часовой стрелке.</summary>
    public int Rotation { get => _rotation; set => Set(ref _rotation, value); }
    public bool KeepAspectRatio { get => _keepAspectRatio; set => Set(ref _keepAspectRatio, value); }
    public double ActiveAspect { get => _activeAspect; set => Set(ref _activeAspect, value); }

    /// <summary>Имя устройства отображения. Пустая строка означает основной экран.</summary>
    public string MonitorDeviceName { get => _monitorDeviceName; set => Set(ref _monitorDeviceName, value); }
}

public sealed class PressureSettings : ObservableObject
{
    private bool _enabled = true;
    private int _rawPressureMax = 1700;
    private int _pressureMinRaw = 1080;
    private int _contactThreshold = 370;
    private int _releaseHysteresis = 130;
    private int _releaseGraceMs = 24;
    private int _reportTimeoutMs = 140;
    private int _smoothingPercent;
    private double _gamma = 1.0;
    private int _stabilization;
    private int _penButtonDebounceMs = 28;

    /// <summary>Если выключено, наконечник рисует с фиксированным давлением 50%.</summary>
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    /// <summary>
    /// Сырое значение в самой верхней точке над поверхностью (нулевая сила).
    /// Для T501 2024 по контролируемому HID-логу это 1700: в воздухе датчик даёт
    /// raw 1604…1627, поэтому прежние 2048 давали завышенный «Z» в воздухе.
    /// </summary>
    public int RawPressureMax { get => _rawPressureMax; set => Set(ref _rawPressureMax, value); }

    /// <summary>
    /// Сырое значение при самом сильном рабочем нажатии. В контролируемой записи
    /// T501 2024 лёгкое касание давало raw 1195…1295, сильное — 1074…1122.
    /// </summary>
    public int PressureMinRaw { get => _pressureMinRaw; set => Set(ref _pressureMinRaw, value); }

    /// <summary>
    /// Порог Z для начала касания — основной признак контакта. Байт статуса 0x05 —
    /// лишь близкая зона: он появляется до поверхности и сохраняется после подъёма.
    /// При rawPressure ≤ RawPressureMax − ContactThreshold (1330) начинается нажатие.
    /// </summary>
    public int ContactThreshold { get => _contactThreshold; set => Set(ref _contactThreshold, value); }

    /// <summary>
    /// На сколько единиц Z нужно опустить давление ниже порога начала касания,
    /// чтобы отпустить перо. При 370 и 130 касание удерживается до raw≤1460.
    /// </summary>
    public int ReleaseHysteresis { get => _releaseHysteresis; set => Set(ref _releaseHysteresis, value); }

    /// <summary>Сколько миллисекунд короткий провал давления не разрывает штрих.</summary>
    public int ReleaseGraceMs { get => _releaseGraceMs; set => Set(ref _releaseGraceMs, value); }

    /// <summary>Тишина в HID-канале, после которой перо принудительно поднимается.</summary>
    public int ReportTimeoutMs { get => _reportTimeoutMs; set => Set(ref _reportTimeoutMs, value); }

    /// <summary>Сглаживание давления, 0..90 процентов.</summary>
    public int SmoothingPercent { get => _smoothingPercent; set => Set(ref _smoothingPercent, value); }

    /// <summary>Гамма кривой давления: меньше 1 — мягче, больше 1 — жёстче.</summary>
    public double Gamma { get => _gamma; set => Set(ref _gamma, value); }

    /// <summary>Адаптивная стабилизация координат, 0..100. 0 — выключена.</summary>
    public int Stabilization { get => _stabilization; set => Set(ref _stabilization, value); }

    /// <summary>
    /// Сколько миллисекунд боковая кнопка пера должна удерживать новое состояние,
    /// чтобы оно применилось. Поглощает короткие «отваливания» кнопки в HID-потоке.
    /// </summary>
    public int PenButtonDebounceMs { get => _penButtonDebounceMs; set => Set(ref _penButtonDebounceMs, value); }
}

public sealed class OutputSettings : ObservableObject
{
    private OutputMode _mode = OutputMode.PenInk;
    private bool _topKeysEnabled = true;
    private bool _minimizeToTray = true;
    private bool _startWithWindows;
    private bool _startDriverOnLaunch = true;
    private bool _startMinimized;
    private bool _writeLogFile = true;

    public OutputMode Mode { get => _mode; set => Set(ref _mode, value); }
    public bool TopKeysEnabled { get => _topKeysEnabled; set => Set(ref _topKeysEnabled, value); }
    public bool MinimizeToTray { get => _minimizeToTray; set => Set(ref _minimizeToTray, value); }
    public bool StartWithWindows { get => _startWithWindows; set => Set(ref _startWithWindows, value); }
    public bool StartDriverOnLaunch { get => _startDriverOnLaunch; set => Set(ref _startDriverOnLaunch, value); }
    public bool StartMinimized { get => _startMinimized; set => Set(ref _startMinimized, value); }
    public bool WriteLogFile { get => _writeLogFile; set => Set(ref _writeLogFile, value); }
}

public sealed class ButtonBinding : ObservableObject
{
    private string _name = "";
    private string _action = "";

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Action { get => _action; set => Set(ref _action, value); }
}

/// <summary>Полностью сериализуемая конфигурация драйвера.</summary>
public sealed class AppSettings : ObservableObject
{
    public const int CurrentVersion = 4;
    public const int TabletButtonCount = 12;
    public const int TopKeyCount = 10;

    private int _version = CurrentVersion;
    private AreaSettings _area = new();
    private PressureSettings _pressure = new();
    private OutputSettings _output = new();
    private List<ButtonBinding> _tabletButtons = [];
    private List<ButtonBinding> _topKeys = [];
    private string _penButton1Action = "mouse:right";
    private string _penButton2Action = "mouse:middle";

    public AppSettings()
    {
        _tabletButtons = DefaultTabletButtons();
        _topKeys = DefaultTopKeys();
    }

    public int Version { get => _version; set => Set(ref _version, value); }
    public AreaSettings Area { get => _area; set => Set(ref _area, value); }
    public PressureSettings Pressure { get => _pressure; set => Set(ref _pressure, value); }
    public OutputSettings Output { get => _output; set => Set(ref _output, value); }
    public List<ButtonBinding> TabletButtons { get => _tabletButtons; set => Set(ref _tabletButtons, value); }
    public List<ButtonBinding> TopKeys { get => _topKeys; set => Set(ref _topKeys, value); }

    /// <summary>Действие ближней к наконечнику боковой кнопки (сырое значение 4).</summary>
    public string PenButton1Action { get => _penButton1Action; set => Set(ref _penButton1Action, value); }

    /// <summary>Действие дальней боковой кнопки (сырое значение 6).</summary>
    public string PenButton2Action { get => _penButton2Action; set => Set(ref _penButton2Action, value); }

    public static List<ButtonBinding> DefaultTabletButtons() =>
    [
        new() { Name = "E", Action = "E" },
        new() { Name = "B", Action = "mode:toggle" },
        new() { Name = "Ctrl −", Action = "Ctrl+Minus" },
        new() { Name = "Ctrl +", Action = "Ctrl+Plus" },
        new() { Name = "[", Action = "[" },
        new() { Name = "]", Action = "]" },
        new() { Name = "↑", Action = "PageUp" },
        new() { Name = "Tab", Action = "Tab" },
        new() { Name = "↓", Action = "PageDown" },
        new() { Name = "Space", Action = "Space" },
        new() { Name = "Ctrl", Action = "LeftCtrl" },
        new() { Name = "Alt", Action = "LeftAlt" }
    ];

    public static List<ButtonBinding> DefaultTopKeys() =>
    [
        new() { Name = "Mute", Action = "VolumeMute" },
        new() { Name = "Громкость −", Action = "VolumeDown" },
        new() { Name = "Громкость +", Action = "VolumeUp" },
        new() { Name = "Заметка", Action = "LaunchMediaSelect" },
        new() { Name = "Play / пауза", Action = "MediaPlayPause" },
        new() { Name = "Назад", Action = "MediaPrev" },
        new() { Name = "Вперёд", Action = "MediaNext" },
        new() { Name = "Домой", Action = "BrowserHome" },
        new() { Name = "Калькулятор", Action = "Calculator" },
        new() { Name = "Рабочий стол", Action = "Win+D" }
    ];

    public static AppSettings CreateDefault() => new();

    public AppSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, SettingsStore.JsonOptions);
        var copy = JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.JsonOptions) ?? new AppSettings();
        copy.Normalize();
        return copy;
    }

    /// <summary>Приводит значения из повреждённого или старого файла к безопасным границам.</summary>
    public void Normalize()
    {
        Area ??= new AreaSettings();
        Pressure ??= new PressureSettings();
        Output ??= new OutputSettings();

        Area.Left = Math.Clamp(Area.Left, 0, 4094);
        Area.Top = Math.Clamp(Area.Top, 0, 4094);
        Area.Right = Math.Clamp(Area.Right, Area.Left + 1, 4095);
        Area.Bottom = Math.Clamp(Area.Bottom, Area.Top + 1, 4095);
        Area.Rotation = Area.Rotation is 0 or 90 or 180 or 270 ? Area.Rotation : 0;
        Area.ActiveAspect = Math.Clamp(Area.ActiveAspect, 0.25, 4.0);

        Pressure.RawPressureMax = Math.Clamp(Pressure.RawPressureMax, 1024, 4096);
        Pressure.ContactThreshold = Math.Clamp(Pressure.ContactThreshold, 0, 1800);
        // Между порогом касания и максимумом должен оставаться хотя бы небольшой диапазон.
        int maxMinRaw = Pressure.RawPressureMax - Pressure.ContactThreshold - 32;
        Pressure.PressureMinRaw = Math.Clamp(Pressure.PressureMinRaw, 0, Math.Max(0, maxMinRaw));
        Pressure.ReleaseHysteresis = Math.Clamp(Pressure.ReleaseHysteresis, 0, 300);
        Pressure.ReleaseGraceMs = Math.Clamp(Pressure.ReleaseGraceMs, 0, 150);
        Pressure.ReportTimeoutMs = Math.Clamp(Pressure.ReportTimeoutMs, 30, 1000);
        Pressure.SmoothingPercent = Math.Clamp(Pressure.SmoothingPercent, 0, 90);
        Pressure.Gamma = Math.Clamp(Pressure.Gamma, 0.3, 3.0);
        Pressure.Stabilization = Math.Clamp(Pressure.Stabilization, 0, 100);
        Pressure.PenButtonDebounceMs = Math.Clamp(Pressure.PenButtonDebounceMs, 0, 120);

        NormalizeBindings(ref _tabletButtons, DefaultTabletButtons(), TabletButtonCount);
        NormalizeBindings(ref _topKeys, DefaultTopKeys(), TopKeyCount);
        PenButton1Action ??= "";
        PenButton2Action ??= "";
        Area.MonitorDeviceName ??= "";
        Version = CurrentVersion;
    }

    private static void NormalizeBindings(ref List<ButtonBinding> list, List<ButtonBinding> defaults, int count)
    {
        if (list == null)
        {
            list = defaults;
            return;
        }
        while (list.Count < count)
        {
            var d = defaults[list.Count];
            list.Add(new ButtonBinding { Name = d.Name, Action = d.Action });
        }
        if (list.Count > count)
            list.RemoveRange(count, list.Count - count);
        for (int i = 0; i < count; i++)
        {
            list[i] ??= new ButtonBinding();
            if (string.IsNullOrWhiteSpace(list[i].Name))
                list[i].Name = defaults[i].Name;
            list[i].Action ??= "";
        }
    }
}

/// <summary>Снимок состояния драйвера для интерфейса. Не изменяется после публикации.</summary>
public sealed class TelemetrySnapshot
{
    public EngineState State { get; init; }
    public string StateText { get; init; } = "";
    public string Detail { get; init; } = "";
    public string? LastError { get; init; }
    public OutputMode Mode { get; init; }
    public string DeviceName { get; init; } = "T501 / T605 (08F2:6811)";
    public string DevicePath { get; init; } = "";
    public bool IsSimulated { get; init; }
    public long TotalReports { get; init; }
    public long DuplicateReports { get; init; }
    public long InvalidReports { get; init; }
    public long TimeoutReleases { get; init; }
    public long Reconnects { get; init; }
    public long ReadErrors { get; init; }
    public double ReportRate { get; init; }
    public long UptimeMs { get; init; }
    public int RawX { get; init; }
    public int RawY { get; init; }
    public int RawPressure { get; init; }
    public int RawZ { get; init; }
    public int RawStatus { get; init; }
    public int Pressure { get; init; }
    public int ScreenX { get; init; }
    public int ScreenY { get; init; }
    public bool InContact { get; init; }
    public bool InRange { get; init; }
    public bool InTopArea { get; init; }
    public int PenButtons { get; init; }
    public int TabletButtons { get; init; }
    public int TopKeyIndex { get; init; } = -1;
    public bool TopKeyPressed { get; init; }
    public string LastRawHex { get; init; } = "";
}

public static class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AppSettings Load(string path, out string? warning)
    {
        warning = null;
        try
        {
            if (!File.Exists(path))
                return AppSettings.CreateDefault();
            var json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings == null)
            {
                warning = "Файл настроек пуст — загружены значения по умолчанию.";
                return AppSettings.CreateDefault();
            }
            SettingsMigrations.Apply(settings);
            settings.Normalize();
            return settings;
        }
        catch (Exception ex)
        {
            warning = "Не удалось прочитать настройки: " + ex.Message;
            return AppSettings.CreateDefault();
        }
    }

    public static void Save(string path, AppSettings settings)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public static AppSettings LoadFromText(string json)
    {
        var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        SettingsMigrations.Apply(s);
        s.Normalize();
        return s;
    }

    public static string ToJson(AppSettings settings) => JsonSerializer.Serialize(settings, JsonOptions);
}

/// <summary>Одноразовые миграции сохранённых профилей между версиями.</summary>
public static class SettingsMigrations
{
    public static void Apply(AppSettings settings)
    {
        // v1: полная шкала давления заканчивалась на сыром значении 900. На T501 2024
        // сильное нажатие реально даёт ~1250–1300, из-за чего шкала упиралась в ~40 %.
        // Если пользователь ещё не менял калибровку (RawPressureMax=2048, ContactThreshold=550),
        // переводим старый слишком "горячий" максимум на новое значение по умолчанию.
        if (settings.Version < 2)
        {
            if (settings.Pressure.RawPressureMax == 2048 &&
                settings.Pressure.ContactThreshold == 550 &&
                settings.Pressure.PressureMinRaw < 1250)
            {
                settings.Pressure.PressureMinRaw = 1250;
            }
            settings.Version = 2;
        }

        // v2 → v3: живая запись T501 2024 показала, что опорная точка Z — около 1700,
        // а не 2048. Старые дефолтные 2048/550/1250 поднимали Z в воздухе выше порога.
        // Если база Z ещё старая (2048), это профиль старой шкалы — даже если
        // пользователь двигал порог/максимум, пытаясь укротить прыжки. Переводим
        // такую базу на новую шкалу целиком; профили с другой базой не трогаем.
        if (settings.Version < 3)
        {
            if (settings.Pressure.RawPressureMax == 2048)
            {
                settings.Pressure.RawPressureMax = 1700;
                settings.Pressure.ContactThreshold = 50;
                settings.Pressure.PressureMinRaw = 1250;
            }
            settings.Version = 3;
        }

        // v3 → v4: контролируемая запись с подписанными фазами показала, что status
        // 0x05 — близкая зона, а не касание: он приходил при raw 1584, тогда как
        // реальное лёгкое касание давало raw 1195…1295. Контакт снова определяет
        // давление, но с проверенной границей: старт при Z≥370 (raw≤1330), удержание
        // с гистерезисом 130 (отпускание при Z<240, raw>1460), максимум при raw1080.
        if (settings.Version < 4)
        {
            if (settings.Pressure.RawPressureMax == 1700 &&
                settings.Pressure.PressureMinRaw == 1250 &&
                settings.Pressure.ContactThreshold == 50)
            {
                settings.Pressure.PressureMinRaw = 1080;
                settings.Pressure.ContactThreshold = 370;
                settings.Pressure.ReleaseHysteresis = 130;
            }
            settings.Version = 4;
        }
    }
}
