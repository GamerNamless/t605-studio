using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using T605.Core;

namespace T605.Driver.Controls;

/// <summary>Наглядная схема: вся сырая поверхность с физическими пропорциями планшета и выбранная область.</summary>
public sealed class TabletAreaDiagram : FrameworkElement
{
    public static readonly DependencyProperty AreaProperty =
        DependencyProperty.Register(nameof(Area), typeof(AreaSettings), typeof(TabletAreaDiagram),
            new FrameworkPropertyMetadata(null, OnAreaChanged));

    public AreaSettings? Area
    {
        get => (AreaSettings?)GetValue(AreaProperty);
        set => SetValue(AreaProperty, value);
    }

    public TabletAreaDiagram()
    {
        MinHeight = 190;
        SnapsToDevicePixels = true;
        IsHitTestVisible = false;
    }

    private static void OnAreaChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var diagram = (TabletAreaDiagram)d;
        if (e.OldValue is AreaSettings oldArea)
            oldArea.PropertyChanged -= diagram.OnAreaPropertyChanged;
        if (e.NewValue is AreaSettings newArea)
            newArea.PropertyChanged += diagram.OnAreaPropertyChanged;
        diagram.InvalidateVisual();
    }

    private void OnAreaPropertyChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20)
            return;

        var outer = new Rect(0, 0, w, h);
        var bg = new LinearGradientBrush(Color.FromRgb(15, 22, 35), Color.FromRgb(10, 15, 24), new Point(0, 0), new Point(1, 1));
        dc.DrawRoundedRectangle(bg, new Pen(new SolidColorBrush(Color.FromArgb(90, 96, 124, 170)), 1.2), outer, 14, 14);

        var area = Area ?? new AreaSettings();
        double padX = 30, padY = 24;
        double maxW = w - padX * 2;
        double maxH = h - padY * 2;
        // Сырые оси имеют одинаковый диапазон 0…4095, но физически планшет
        // прямоугольный. ActiveAspect — отношение ширины к высоте (T501 2024 ≈ 1.60).
        // Поэтому схема строится прямоугольником, вписанным в доступное место.
        double aspect = Math.Clamp(area.ActiveAspect, 0.25, 4.0);
        double fieldW = maxW;
        double fieldH = fieldW / aspect;
        if (fieldH > maxH)
        {
            fieldH = maxH;
            fieldW = fieldH * aspect;
        }
        var field = new Rect((w - fieldW) / 2, (h - fieldH) / 2, fieldW, fieldH);

        var fieldBrush = new SolidColorBrush(Color.FromRgb(16, 24, 38));
        var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(150, 72, 90, 124)), 1.2);
        dc.DrawRoundedRectangle(fieldBrush, borderPen, field, 10, 10);

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(34, 138, 158, 196)), 1.0) { DashStyle = new DashStyle([3, 5], 0) };
        for (int i = 1; i < 8; i++)
        {
            double x = field.Left + field.Width * i / 8.0;
            double y = field.Top + field.Height * i / 8.0;
            dc.DrawLine(gridPen, new Point(x, field.Top), new Point(x, field.Bottom));
            dc.DrawLine(gridPen, new Point(field.Left, y), new Point(field.Right, y));
        }

        double l = Math.Clamp(Math.Min(area.Left, area.Right) / 4095.0, 0, 1);
        double r = Math.Clamp(Math.Max(area.Left, area.Right) / 4095.0, 0, 1);
        double t = Math.Clamp(Math.Min(area.Top, area.Bottom) / 4095.0, 0, 1);
        double b = Math.Clamp(Math.Max(area.Top, area.Bottom) / 4095.0, 0, 1);
        var active = new Rect(field.Left + l * field.Width, field.Top + t * field.Height,
            Math.Max(2, (r - l) * field.Width), Math.Max(2, (b - t) * field.Height));

        // Затемняем нерабочую часть.
        var dim = new SolidColorBrush(Color.FromArgb(135, 5, 9, 15));
        dc.DrawRectangle(dim, null, new Rect(field.Left, field.Top, field.Width, active.Top - field.Top));
        dc.DrawRectangle(dim, null, new Rect(field.Left, active.Bottom, field.Width, field.Bottom - active.Bottom));
        dc.DrawRectangle(dim, null, new Rect(field.Left, active.Top, active.Left - field.Left, active.Height));
        dc.DrawRectangle(dim, null, new Rect(active.Right, active.Top, field.Right - active.Right, active.Height));

        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(35, 77, 224, 193)), null, active, 7, 7);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(77, 224, 193)), 2.0), active, 7, 7);

        // Ручки области.
        var handleFill = new SolidColorBrush(Color.FromRgb(77, 224, 193));
        var border = new SolidColorBrush(Color.FromRgb(10, 17, 27));
        foreach (var p in new[] { new Point(active.Left, active.Top), new Point(active.Right, active.Top),
                     new Point(active.Left, active.Bottom), new Point(active.Right, active.Bottom) })
        {
            dc.DrawEllipse(border, null, p, 5.0, 5.0);
            dc.DrawEllipse(handleFill, null, p, 3.0, 3.0);
        }

        var typeface = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var dimText = new SolidColorBrush(Color.FromRgb(100, 114, 140));
        var label = new FormattedText($"X {area.Left}…{area.Right}   ·   Y {area.Top}…{area.Bottom}",
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 12, new SolidColorBrush(Color.FromRgb(185, 200, 226)), dpi);
        dc.DrawText(label, new Point((w - label.Width) / 2, 7));
        var zero = new FormattedText("0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, dimText, dpi);
        dc.DrawText(zero, new Point(field.Left - 4, field.Bottom + 4));
        var max = new FormattedText("4095", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, dimText, dpi);
        dc.DrawText(max, new Point(field.Right - max.Width + 4, field.Bottom + 4));
    }
}
