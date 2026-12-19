using System.Windows;
using System.Windows.Controls;
using T605.Core;
using T605.Driver.ViewModels;

namespace T605.Driver.Views;

public partial class OverviewPage : UserControl
{
    private MainViewModel? _vm;

    public OverviewPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            _vm.TelemetryRendered -= OnTelemetry;
        _vm = DataContext as MainViewModel;
        if (_vm == null)
            return;
        _vm.TelemetryRendered += OnTelemetry;
        OnTelemetry(_vm.Telemetry);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            _vm.TelemetryRendered -= OnTelemetry;
        _vm = null;
    }

    private void OnTelemetry(TelemetrySnapshot snapshot)
    {
        if (_vm == null)
            return;
        Preview.UpdateTelemetry(snapshot, _vm.Settings.Area);
    }
}
