using System.Globalization;
using System.Windows;
using System.Windows.Media;
using T605.Core;

namespace T605.Driver.Controls;

/// <summary>Живой монитор пера: рисует траекторию с толщиной по давлению.</summary>
public sealed class PenPreviewControl : FrameworkElement
{
    private readonly struct TrailPoint
    {
        public double U { get; init; }
        public double V { get; init; }
        public double Pressure { get; init; }
    }

    private readonly List<TrailPoint> _trail = new();
    private bool _lastContact;
    private double _curU = 0.5, _curV = 0.5, _curPressure;
    private bool _hasCursor;
    private bool _inContact;
    private int _areaLeft, _areaTop, _areaRight = 4095, _areaBottom = 4095;
    private static readonly Brush BgBrush = Frozen(new SolidColorBrush(Color.FromRgb(13, 19, 29)));
    private static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(77, 224, 193)));
    private static readonly Brush AccentAlt = Frozen(new SolidColorBrush(Color.FromRgb(138, 124, 255)));
    private static readonly Brush TextDim = Frozen(new SolidColorBrush(Color.FromRgb(100, 114, 140)));
    private static readonly Pen BorderPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(90, 96, 124, 170)), 1.2));
    private static readonly Pen FramePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(70, 112, 140, 190)), 1.0));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(32, 140, 164, 208)), 1.0));
    private static readonly Brush DotBrush = Frozen(new SolidColorBrush(Color.FromArgb(55, 160, 184, 230)));

    public PenPreviewControl()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        MinHeight = 220;
        IsHitTestVisible = false;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    public void UpdateTelemetry(TelemetrySnapshot t, AreaSettings area)
    {
        _areaLeft = Math.Min(area.Left, area.Right - 1);
        _areaTop = Math.Min(area.Top, area.Bottom - 1);
        _areaRight = Math.Max(area.Right, _areaLeft + 1);
        _areaBottom = Math.Max(area.Bottom, _areaTop + 1);

        if (t.InTopArea || (t.RawX == 0 && t.RawY == 0 && t.RawPressure == 0))
        {
            _inContact = false;
            _lastContact = false;
            _hasCursor = false;
            InvalidateVisual();
            return;
        }

        _curU = Math.Clamp((t.RawX - _areaLeft) / (double)(_areaRight - _areaLeft), 0, 1);
        _curV = Math.Clamp((t.RawY - _areaTop) / (double)(_areaBottom - _areaTop), 0, 1);
        _curPressure = Math.Clamp(t.Pressure / 1024.0, 0, 1);
        _inContact = t.InContact;
        _hasCursor = t.InRange || t.InContact;

        if (t.InContact)
        {
            if (!_lastContact)
            {
                _trail.Clear();
                _trail.Add(new TrailPoint { U = _curU, V = _curV, Pressure = _curPressure });
            }
            else
            {
                _trail.Add(new TrailPoint { U = _curU, V = _curV, Pressure = _curPressure });
                if (_trail.Count > 2200)
                    _trail.RemoveRange(0, _trail.Count - 2200);
            }
        }
        _lastContact = t.InContact;
        InvalidateVisual();
    }

    public void Clear()
    {
        _trail.Clear();
        _lastContact = false;
        _hasCursor = false;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20)
            return;

        var outer = new Rect(0, 0, w, h);
        var bg = new LinearGradientBrush(Color.FromRgb(15, 22, 35), Color.FromRgb(10, 15, 24), new Point(0, 0), new Point(1, 1));
        bg.Freeze();
        dc.DrawRoundedRectangle(bg, BorderPen, outer, 16, 16);
        dc.PushClip(new RectangleGeometry(outer, 16, 16));

        // Мягкие цветовые пятна для глубины.
        var glow1 = new RadialGradientBrush(Color.FromArgb(36, 77, 224, 193), Color.FromArgb(0, 77, 224, 193));
        dc.DrawEllipse(glow1, null, new Point(w * 0.82, h * 0.12), w * 0.42, h * 0.55);
        var glow2 = new RadialGradientBrush(Color.FromArgb(40, 138, 124, 255), Color.FromArgb(0, 138, 124, 255));
        dc.DrawEllipse(glow2, null, new Point(w * 0.12, h * 0.92), w * 0.45, h * 0.55);

        const double pad = 26;
        var tablet = new Rect(pad, pad, Math.Max(1, w - pad * 2), Math.Max(1, h - pad * 2));

        // Точечная сетка.
        double step = 28;
        for (double y = tablet.Top + 12; y < tablet.Bottom; y += step)
        for (double x = tablet.Left + 12; x < tablet.Right; x += step)
            dc.DrawEllipse(DotBrush, null, new Point(x, y), 1.15, 1.15);

        // Контур рабочей области и оси.
        dc.DrawRoundedRectangle(null, FramePen, tablet, 12, 12);
        dc.DrawLine(GridPen, new Point(tablet.Left + tablet.Width / 2, tablet.Top + 10),
            new Point(tablet.Left + tablet.Width / 2, tablet.Bottom - 10));
        dc.DrawLine(GridPen, new Point(tablet.Left + 10, tablet.Top + tablet.Height / 2),
            new Point(tablet.Right - 10, tablet.Top + tablet.Height / 2));

        if (_trail.Count > 0)
        {
            Point ToPoint(TrailPoint p) => new(tablet.Left + p.U * tablet.Width, tablet.Top + p.V * tablet.Height);

            // Первый проход — мягкое свечение под штрихом.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 1; i < _trail.Count; i++)
                {
                    var a = _trail[i - 1];
                    var b = _trail[i];
                    var p0 = ToPoint(a);
                    var p1 = ToPoint(b);
                    double pressure = (a.Pressure + b.Pressure) * 0.5;
                    Color c = Lerp(Color.FromRgb(138, 124, 255), Color.FromRgb(77, 224, 193), Math.Clamp(pressure * 1.2, 0, 1));
                    double thickness = 1.5 + pressure * 8.5;
                    if (pass == 0)
                    {
                        var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(38, c.R, c.G, c.B)), thickness + 7)
                        {
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round
                        };
                        dc.DrawLine(glowPen, p0, p1);
                    }
                    else
                    {
                        var pen = new Pen(new SolidColorBrush(c), thickness)
                        {
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round
                        };
                        dc.DrawLine(pen, p0, p1);
                    }
                }
            }
        }

        if (_hasCursor)
        {
            var pt = new Point(tablet.Left + _curU * tablet.Width, tablet.Top + _curV * tablet.Height);
            if (_inContact)
            {
                double r = 9 + _curPressure * 14;
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(34, 77, 224, 193)), null, pt, r, r);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(55, 77, 224, 193)), null, pt, r * 0.6, r * 0.6);
                dc.DrawEllipse(Brushes.White, null, pt, 2.6, 2.6);
            }
            else
            {
                dc.DrawEllipse(null, new Pen(AccentAlt, 1.8), pt, 5.5, 5.5);
                dc.DrawEllipse(AccentAlt, null, pt, 1.8, 1.8);
            }
        }
        else if (_trail.Count == 0)
        {
            var text = new FormattedText("Здесь появится штрих пера",
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                14, TextDim, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point((w - text.Width) / 2, h / 2 + 34));
            var cross = new Pen(new SolidColorBrush(Color.FromArgb(85, 138, 124, 255)), 1.5);
            dc.DrawLine(cross, new Point(w / 2 - 10, tablet.Top + tablet.Height * 0.5 - 28),
                new Point(w / 2 + 10, tablet.Top + tablet.Height * 0.5 - 28));
            dc.DrawLine(cross, new Point(w / 2, tablet.Top + tablet.Height * 0.5 - 38),
                new Point(w / 2, tablet.Top + tablet.Height * 0.5 - 18));
        }

        dc.Pop();
    }

    private static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }
}
