using T605.Core;
using T605.Driver.Input;

namespace T605.Driver.Services;

/// <summary>Генерирует синтетическую «восьмёрку» через тот же PenPipeline, что и HID.</summary>
public static class DemoStrokeRunner
{
    public sealed class Preview
    {
        public TelemetrySnapshot Telemetry { get; init; } = new();
        public bool IsContact { get; init; }
        public double U { get; init; }
        public double V { get; init; }
    }

    public static void Run(
        AppSettings settings,
        ScreenInfo screen,
        Action<Preview> onUpdate,
        bool inject,
        CancellationToken ct)
    {
        var s = settings.Clone();
        var pipeline = new PenPipeline();
        InputInjector? injector = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long total = 0;
        try
        {
            if (inject)
                injector = new InputInjector(OutputMode.PenInk);

            int rawLeft = s.Area.Left, rawTop = s.Area.Top;
            int rawWidth = Math.Max(1, s.Area.Right - s.Area.Left);
            int rawHeight = Math.Max(1, s.Area.Bottom - s.Area.Top);
            double threshold = s.Pressure.ContactThreshold;
            double span = Math.Max(1, s.Pressure.RawPressureMax - s.Pressure.PressureMinRaw - s.Pressure.ContactThreshold);
            double hoverZ = Math.Min(Math.Max(10, threshold * 0.35), threshold - 10);
            int hoverRaw = (int)Math.Round(s.Pressure.RawPressureMax - hoverZ);

            RawReport MakeReport(double u, double v, double z, byte penButton = 2)
            {
                int x = Math.Clamp((int)Math.Round(rawLeft + u * rawWidth), 0, 65535);
                int y = Math.Clamp((int)Math.Round(rawTop + v * rawHeight), 0, 65535);
                int rawP = Math.Clamp((int)Math.Round(s.Pressure.RawPressureMax - z), 0, ushort.MaxValue);
                return new RawReport((ushort)x, (ushort)y, (ushort)rawP, penButton, T501Protocol.AuxIdle, true);
            }

            void Emit(RawReport report)
            {
                var p = pipeline.Process(report, sw.ElapsedMilliseconds, s, screen);
                if (!p.Duplicate)
                    injector?.InjectPen(p);
                total++;
                onUpdate(new Preview
                {
                    IsContact = p.InContact,
                    U = p.NormX,
                    V = p.NormY,
                    Telemetry = new TelemetrySnapshot
                    {
                        State = EngineState.Simulating,
                        StateText = "Демо-штрих",
                        Mode = OutputMode.PenInk,
                        TotalReports = total,
                        RawX = report.X,
                        RawY = report.Y,
                        RawPressure = report.RawPressure,
                        RawZ = report.RawPressure < s.Pressure.RawPressureMax ? s.Pressure.RawPressureMax - report.RawPressure : 0,
                        Pressure = p.Pressure,
                        ScreenX = p.ScreenX,
                        ScreenY = p.ScreenY,
                        InContact = p.InContact,
                        InRange = p.InRange,
                        PenButtons = p.PenButtons,
                        LastRawHex = "ДЕМО"
                    }
                });
            }

            // Несколько точек наведения, затем плавная восьмёрка с нарастанием и спадом давления.
            for (int i = 0; i < 4; i++)
            {
                ct.ThrowIfCancellationRequested();
                double a = i * 0.8;
                Emit(MakeReport(0.5 + 0.10 * Math.Cos(a), 0.5 + 0.10 * Math.Sin(a), hoverZ));
                Thread.Sleep(8);
            }

            const int frames = 190;
            for (int i = 0; i < frames; i++)
            {
                ct.ThrowIfCancellationRequested();
                double t = i / (double)(frames - 1);
                double angle = t * Math.PI * 2.0;
                double u = 0.5 + 0.30 * Math.Sin(angle);
                double v = 0.5 + 0.28 * Math.Sin(angle * 2.0) * 0.92;
                double breath = 0.5 + 0.5 * Math.Sin(angle * 2.0 - Math.PI / 2.0);
                double pressureFactor = Math.Clamp(0.22 + 0.78 * breath, 0.0, 1.0);
                // Небольшой «дребезг» у начала штриха — конвейер должен его поглотить.
                if (i is 12 or 13)
                    pressureFactor = 0.02;
                double z = threshold + span * pressureFactor;
                Emit(MakeReport(u, v, z));
                Thread.Sleep(8);
            }

            // Воздух: после grace-интервала должен прийти Up.
            for (int i = 0; i < 8; i++)
            {
                ct.ThrowIfCancellationRequested();
                Emit(MakeReport(0.5, 0.5, hoverZ));
                Thread.Sleep(8);
            }
        }
        finally
        {
            if (injector != null)
            {
                var up = pipeline.ForceRelease();
                try { if (up.Event == PenEventKind.Up) injector.InjectPen(up); } catch { }
                injector.Dispose();
            }
        }
    }
}
