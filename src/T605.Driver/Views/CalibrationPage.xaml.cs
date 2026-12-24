using System.Windows;
using System.Windows.Controls;
using T605.Core;
using T605.Driver.ViewModels;

namespace T605.Driver.Views;

public partial class CalibrationPage : UserControl
{
    public CalibrationPage()
    {
        InitializeComponent();
    }

    private void ResetCalibration_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;
        var d = new PressureSettings();
        vm.Settings.Pressure.RawPressureMax = d.RawPressureMax;
        vm.Settings.Pressure.ContactThreshold = d.ContactThreshold;
        vm.Settings.Pressure.ContactRetentionRaw = d.ContactRetentionRaw;
        vm.Settings.Pressure.PressureMinRaw = d.PressureMinRaw;
        vm.Settings.Pressure.ReleaseHysteresis = d.ReleaseHysteresis;
        vm.Settings.Pressure.ReleaseGraceMs = d.ReleaseGraceMs;
        vm.Settings.Pressure.ReportTimeoutMs = d.ReportTimeoutMs;
        vm.Settings.Pressure.SmoothingPercent = d.SmoothingPercent;
        vm.Settings.Pressure.Gamma = d.Gamma;
        vm.Settings.Pressure.Stabilization = d.Stabilization;
        vm.Settings.Pressure.Enabled = d.Enabled;
        vm.Settings.Pressure.PenButtonDebounceMs = d.PenButtonDebounceMs;
    }
}
