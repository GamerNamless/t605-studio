using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace T605.Driver.Controls;

public partial class SettingSlider : UserControl
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(SettingSlider), new PropertyMetadata(""));

    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(SettingSlider), new PropertyMetadata("", OnHintChanged));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(SettingSlider), new PropertyMetadata(0.0));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(SettingSlider), new PropertyMetadata(100.0));

    public static readonly DependencyProperty SmallChangeProperty =
        DependencyProperty.Register(nameof(SmallChange), typeof(double), typeof(SettingSlider), new PropertyMetadata(1.0));

    public static readonly DependencyProperty LargeChangeProperty =
        DependencyProperty.Register(nameof(LargeChange), typeof(double), typeof(SettingSlider), new PropertyMetadata(10.0));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(SettingSlider),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged, CoerceSliderValue));

    public static readonly DependencyProperty ValueFormatProperty =
        DependencyProperty.Register(nameof(ValueFormat), typeof(string), typeof(SettingSlider), new PropertyMetadata("0", OnFormatChanged));

    public static readonly DependencyProperty SuffixProperty =
        DependencyProperty.Register(nameof(Suffix), typeof(string), typeof(SettingSlider), new PropertyMetadata("", OnFormatChanged));

    public SettingSlider()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            HintBlock.Visibility = string.IsNullOrEmpty(Hint) ? Visibility.Collapsed : Visibility.Visible;
            UpdateLabel();
        };
    }

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double SmallChange { get => (double)GetValue(SmallChangeProperty); set => SetValue(SmallChangeProperty, value); }
    public double LargeChange { get => (double)GetValue(LargeChangeProperty); set => SetValue(LargeChangeProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string ValueFormat { get => (string)GetValue(ValueFormatProperty); set => SetValue(ValueFormatProperty, value); }
    public string Suffix { get => (string)GetValue(SuffixProperty); set => SetValue(SuffixProperty, value); }

    private static object CoerceSliderValue(DependencyObject d, object baseValue)
    {
        var slider = (SettingSlider)d;
        double value = (double)baseValue;
        if (double.IsNaN(value))
            value = slider.Minimum;
        // Во время загрузки XAML Minimum и Maximum задаются по очереди, поэтому
        // временно возможна ситуация Minimum > Maximum. Не бросаем исключение.
        double lo = Math.Min(slider.Minimum, slider.Maximum);
        double hi = Math.Max(slider.Minimum, slider.Maximum);
        return Math.Clamp(value, lo, hi);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SettingSlider)d).UpdateLabel();

    private static void OnFormatChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SettingSlider)d).UpdateLabel();

    private static void OnHintChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var slider = (SettingSlider)d;
        slider.HintBlock.Visibility = string.IsNullOrEmpty(slider.Hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateLabel()
    {
        if (ValueLabel == null)
            return;
        ValueLabel.Text = Value.ToString(string.IsNullOrWhiteSpace(ValueFormat) ? "0" : ValueFormat, CultureInfo.CurrentCulture) + Suffix;
    }
}
