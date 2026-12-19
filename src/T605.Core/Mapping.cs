namespace T605.Core;

public sealed record ScreenInfo(
    string DeviceName,
    string DisplayName,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary);

public readonly record struct MappedPoint(double U, double V, int X, int Y);

public static class CoordinateMapper
{
    public static MappedPoint Map(int rawX, int rawY, AreaSettings area, ScreenInfo screen)
    {
        double left = Math.Min(area.Left, area.Right - 1);
        double top = Math.Min(area.Top, area.Bottom - 1);
        double width = Math.Max(1, Math.Abs(area.Right - area.Left));
        double height = Math.Max(1, Math.Abs(area.Bottom - area.Top));

        double u = Math.Clamp((rawX - left) / width, 0.0, 1.0);
        double v = Math.Clamp((rawY - top) / height, 0.0, 1.0);

        if (area.SwapAxes)
            (u, v) = (v, u);
        if (area.InvertX)
            u = 1.0 - u;
        if (area.InvertY)
            v = 1.0 - v;

        int rotation = ((area.Rotation % 360) + 360) % 360;
        rotation = rotation switch { 0 or 90 or 180 or 270 => rotation, _ => 0 };
        (u, v) = rotation switch
        {
            90 => (v, 1.0 - u),
            180 => (1.0 - u, 1.0 - v),
            270 => (1.0 - v, u),
            _ => (u, v)
        };

        double targetLeft = screen.Left;
        double targetTop = screen.Top;
        double targetWidth = Math.Max(1, screen.Width);
        double targetHeight = Math.Max(1, screen.Height);

        if (area.KeepAspectRatio)
        {
            bool transposed = area.SwapAxes ^ (rotation is 90 or 270);
            double sourceAspect = area.ActiveAspect;
            if (transposed && sourceAspect > 0.0001)
                sourceAspect = 1.0 / sourceAspect;
            double targetAspect = targetWidth / targetHeight;
            if (sourceAspect > targetAspect)
            {
                double fittedHeight = targetWidth / sourceAspect;
                targetTop += (targetHeight - fittedHeight) / 2.0;
                targetHeight = fittedHeight;
            }
            else
            {
                double fittedWidth = targetHeight * sourceAspect;
                targetLeft += (targetWidth - fittedWidth) / 2.0;
                targetWidth = fittedWidth;
            }
        }

        int px = (int)Math.Round(targetLeft + u * (targetWidth - 1.0));
        int py = (int)Math.Round(targetTop + v * (targetHeight - 1.0));
        return new MappedPoint(u, v, px, py);
    }
}
