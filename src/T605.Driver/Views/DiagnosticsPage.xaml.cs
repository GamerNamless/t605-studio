using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using T605.Driver.ViewModels;

namespace T605.Driver.Views;

public partial class DiagnosticsPage : UserControl
{
    private MainViewModel? _vm;

    public DiagnosticsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            _vm.LogLines.CollectionChanged -= OnLogChanged;
        _vm = DataContext as MainViewModel;
        if (_vm == null)
            return;
        _vm.LogLines.CollectionChanged += OnLogChanged;
        ScrollToEnd();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            _vm.LogLines.CollectionChanged -= OnLogChanged;
        _vm = null;
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScrollToEnd();

    private void ScrollToEnd()
    {
        if (LogList.Items.Count > 0)
            LogList.ScrollIntoView(LogList.Items[^1]);
    }
}
