using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace T605.Driver.Services;

/// <summary>Автозапуск текущего пользователя через HKCU Run (без прав администратора).</summary>
public static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "T605Studio";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, string? exePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                string? command = exePath != null
                    ? $"\"{exePath}\" --minimized"
                    : BuildAutostartCommand();
                if (string.IsNullOrEmpty(command))
                    return false;
                key.SetValue(ValueName, command);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Собирает команду автозагрузки для текущего способа запуска. Приложение
    /// запускается через подписанный Microsoft dotnet.exe, поэтому в автозагрузку
    /// попадает скрытый VBS-лаунчер, а не dotnet.exe без аргументов.
    /// </summary>
    public static string? BuildAutostartCommand()
    {
        string processPath = Environment.ProcessPath ?? "";
        if (processPath.Length == 0)
            return null;

        if (Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            string entry = Assembly.GetEntryAssembly()?.Location ?? "";
            if (entry.Length == 0)
                entry = Environment.GetCommandLineArgs().FirstOrDefault() ?? "";
            if (entry.Length == 0)
                return null;
            try { entry = Path.GetFullPath(entry); } catch { }

            string dllDir = Path.GetDirectoryName(entry) ?? "";
            string distDir = Path.GetDirectoryName(dllDir) ?? "";
            string launcher = Path.Combine(distDir, "T605 Studio.vbs");
            string wscript = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wscript.exe");
            if (launcher.Length > 0 && File.Exists(launcher) && File.Exists(wscript))
                return $"\"{wscript}\" //B //Nologo \"{launcher}\" --minimized";

            // Запасной вариант, если VBS-лаунчер рядом не найден.
            return $"\"{processPath}\" \"{entry}\" --minimized";
        }

        return $"\"{processPath}\" --minimized";
    }
}
