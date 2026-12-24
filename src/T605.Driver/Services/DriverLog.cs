using System.Globalization;
using System.IO;
using System.Text;

namespace T605.Driver.Services;

/// <summary>Небольшой потокобезопасный журнал: память для UI + файл с ротацией.</summary>
public sealed class DriverLog
{
    private readonly object _gate = new();
    private readonly string? _filePath;
    private bool _fileEnabled;
    private const long MaxBytes = 2 * 1024 * 1024;

    public event Action<string>? LineWritten;
    public string LogsDirectory { get; }

    public DriverLog(string logsDirectory, bool fileEnabled)
    {
        _fileEnabled = fileEnabled;
        LogsDirectory = logsDirectory;
        try
        {
            Directory.CreateDirectory(logsDirectory);
            _filePath = Path.Combine(logsDirectory, "t605-driver.log");
        }
        catch
        {
            _filePath = null;
        }
    }

    public void SetFileEnabled(bool enabled) => _fileEnabled = enabled;

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERR ", message);

    private void Write(string level, string message)
    {
        string line = $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  {level}  {message}";
        lock (_gate)
        {
            if (_fileEnabled && _filePath != null)
            {
                try
                {
                    var info = new FileInfo(_filePath);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string old = _filePath + ".old";
                        File.Move(_filePath, old, overwrite: true);
                    }
                    File.AppendAllText(_filePath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Журнал не должен ломать ввод.
                }
            }
        }
        LineWritten?.Invoke(line);
    }
}
