using System.IO;
using System.Windows;

namespace T605.Driver;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "t605_ui_error.txt"), args.Exception.ToString());
            }
            catch { }
            MessageBox.Show("Непредвиденная ошибка интерфейса:\n" + args.Exception.Message,
                "T605 Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        var window = new MainWindow(startMinimized);
        MainWindow = window;

        // Служебные ключи для автоматических снимков/проверок; пользователю их задавать не нужно.
        int page = -1;
        double scroll = 0;
        bool demoPreview = false, uiSmoke = false;
        foreach (string arg in e.Args)
        {
            if (arg.StartsWith("--page=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg.AsSpan(7), out int p))
                page = p;
            else if (arg.StartsWith("--scroll=", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(arg.AsSpan(9), System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo.InvariantCulture, out double sc))
                scroll = sc;
            else if (arg.Equals("--demo-preview", StringComparison.OrdinalIgnoreCase))
                demoPreview = true;
            else if (arg.Equals("--ui-smoke", StringComparison.OrdinalIgnoreCase))
                uiSmoke = true;
        }
        if (page >= 0)
            window.SelectPageForTest(page);
        if (scroll > 0)
            window.ScrollPageForTest(scroll);
        if (!startMinimized)
            window.Show();
        if (demoPreview && !startMinimized)
            window.StartDemoForTest();
        if (uiSmoke)
            _ = window.RunUiSmokeAsync();
    }
}
