using System.Windows;
using System.Windows.Controls;
using T605.Driver.ViewModels;

namespace T605.Driver.Views;

public partial class MappingPage : UserControl
{
    public MappingPage()
    {
        InitializeComponent();
    }

    private void ResetFullArea_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;
        vm.Settings.Area.Left = 0;
        vm.Settings.Area.Top = 0;
        vm.Settings.Area.Right = 4095;
        vm.Settings.Area.Bottom = 4095;
    }

    private void CenterArea_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;
        vm.Settings.Area.Left = 819;
        vm.Settings.Area.Top = 819;
        vm.Settings.Area.Right = 3276;
        vm.Settings.Area.Bottom = 3276;
    }
}
