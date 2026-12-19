using T605.Core;

namespace T605.Driver.Services;

public static class ScreenService
{
    public static IReadOnlyList<ScreenInfo> GetScreens()
    {
        try
        {
            var result = new List<ScreenInfo>();
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                var s = screens[i];
                string name = $"Экран {i + 1} — {s.Bounds.Width}×{s.Bounds.Height}" + (s.Primary ? " · основной" : "");
                result.Add(new ScreenInfo(s.DeviceName, name, s.Bounds.Left, s.Bounds.Top, s.Bounds.Width, s.Bounds.Height, s.Primary));
            }
            return result;
        }
        catch
        {
            return [];
        }
    }

    public static ScreenInfo Resolve(AreaSettings area, IReadOnlyList<ScreenInfo> screens)
    {
        var chosen = screens.FirstOrDefault(s => string.Equals(s.DeviceName, area.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
        if (chosen != null)
            return chosen;
        return screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault() ?? new ScreenInfo("", "Основной экран", 0, 0, 1920, 1080, true);
    }
}
