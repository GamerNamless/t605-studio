namespace T605.Core;

public enum PenEventKind
{
    None = 0,
    Hover = 1,
    Down = 2,
    Move = 3,
    Up = 4
}

public sealed class ProcessedPointer
{
    public PenEventKind Event { get; init; }
    public bool IsPenReport { get; init; }
    public bool Duplicate { get; init; }
    public bool InRange { get; init; }
    public bool InContact { get; init; }
    public int Pressure { get; init; }
    public int ScreenX { get; init; }
    public int ScreenY { get; init; }
    public double NormX { get; init; }
    public double NormY { get; init; }
    public int RawX { get; init; }
    public int RawY { get; init; }
    public int RawPressure { get; init; }
    public int RawZ { get; init; }
    public double PressureFactor { get; init; }
    public bool InTopArea { get; init; }
    public int TopKeyIndex { get; init; } = -1;
    public bool TopKeyPressed { get; init; }
    public int PenButtons { get; init; }
    public int TabletButtons { get; init; }
}

/// <summary>
/// Сердце драйвера: превращает сырые отчёты в стабильные события пера.
/// Здесь живут антидребезг давления, гистерезис, «льготное» удержание контакта,
/// сглаживание и геометрическое отображение на выбранный экран.
/// Класс не зависит от Windows и полностью проверяется синтетическими отчётами.
/// </summary>
public sealed class PenPipeline
{
    private const double PressureMaximum = 1024.0;
    private const double SpeedThresholdRawUnits = 80.0;

    private RawReport? _lastReport;
    private bool _inRange;
    private bool _contact;
    private bool _releasePending;
    private long _releaseSinceMs;
    private double _smoothedPressure;
    private int _lastPressure = 1;
    private double _smoothNormX;
    private double _smoothNormY;
    private bool _hasSmoothPoint;
    private int _touchFrames;
    private ProcessedPointer _last = new();

    public ProcessedPointer Last => _last;

    public void Reset()
    {
        _lastReport = null;
        _inRange = false;
        _contact = false;
        _releasePending = false;
        _releaseSinceMs = 0;
        _smoothedPressure = 0;
        _lastPressure = 1;
        _smoothNormX = 0;
        _smoothNormY = 0;
        _hasSmoothPoint = false;
        _touchFrames = 0;
        _last = new ProcessedPointer();
    }

    public ProcessedPointer Process(RawReport report, long nowMs, AppSettings settings, ScreenInfo screen)
    {
        var p = settings.Pressure;
        int tabletMask = T501Protocol.DecodeTabletButtons(report.AuxKeysRaw);
        int penButtons = T501Protocol.DecodePenButtons(report.PenButtonRaw);

        bool duplicate = _lastReport.HasValue && _lastReport.Value == report;
        _lastReport = report;
        bool statusAware = T501Protocol.IsKnownPenStatus(report.Status);
        // Отчёты со статусом продолжаем обрабатывать даже при точном повторе:
        // иначе два одинаковых кадра касания не смогли бы подтвердить Down.
        if (duplicate && !statusAware)
        {
            _last = new ProcessedPointer
            {
                Event = PenEventKind.None,
                IsPenReport = report.IsPenReport,
                Duplicate = true,
                InRange = _inRange,
                InContact = _contact,
                Pressure = _contact ? _lastPressure : 0,
                ScreenX = _last.ScreenX,
                ScreenY = _last.ScreenY,
                NormX = _last.NormX,
                NormY = _last.NormY,
                RawX = report.X,
                RawY = report.Y,
                RawPressure = report.RawPressure,
                RawZ = Math.Max(0, p.RawPressureMax - report.RawPressure),
                InTopArea = _last.InTopArea,
                TopKeyIndex = _last.TopKeyIndex,
                TopKeyPressed = _last.TopKeyPressed,
                PenButtons = penButtons,
                TabletButtons = tabletMask
            };
            return _last;
        }

        if (!report.IsPenReport)
        {
            // Пакет содержит только служебные/боковые клавиши. Состояние пера не трогаем,
            // но маску клавиш и кнопок пера возвращаем наверх.
            _touchFrames = 0;
            _last = new ProcessedPointer
            {
                Event = PenEventKind.None,
                IsPenReport = false,
                InRange = _inRange,
                InContact = _contact,
                Pressure = _contact ? _lastPressure : 0,
                ScreenX = _last.ScreenX,
                ScreenY = _last.ScreenY,
                NormX = _last.NormX,
                NormY = _last.NormY,
                RawX = report.X,
                RawY = report.Y,
                RawPressure = report.RawPressure,
                RawZ = Math.Max(0, p.RawPressureMax - report.RawPressure),
                InTopArea = _last.InTopArea,
                TopKeyIndex = _last.TopKeyIndex,
                TopKeyPressed = _last.TopKeyPressed,
                PenButtons = penButtons,
                TabletButtons = tabletMask
            };
            return _last;
        }

        double z = Math.Max(0, p.RawPressureMax - report.RawPressure);

        // Верхняя сенсорная полоса — не часть рабочей области. Перо там не рисует.
        if (T501Protocol.IsTopArea(report.Y))
        {
            bool hadPointer = _inRange;
            _inRange = false;
            _contact = false;
            _releasePending = false;
            _smoothedPressure = 0;
            _hasSmoothPoint = false;
            _touchFrames = 0;
            int index = T501Protocol.DecodeTopKeyIndex(report.X);
            bool pressed = settings.Output.TopKeysEnabled && index >= 0 &&
                           (statusAware ? report.Status == T501Protocol.StatusTouch : z >= p.ContactThreshold);
            _last = new ProcessedPointer
            {
                Event = hadPointer ? PenEventKind.Up : PenEventKind.None,
                IsPenReport = true,
                InRange = false,
                InContact = false,
                Pressure = 0,
                ScreenX = _last.ScreenX,
                ScreenY = _last.ScreenY,
                NormX = _last.NormX,
                NormY = _last.NormY,
                RawX = report.X,
                RawY = report.Y,
                RawPressure = report.RawPressure,
                RawZ = (int)z,
                InTopArea = true,
                TopKeyIndex = index,
                TopKeyPressed = pressed,
                PenButtons = penButtons,
                TabletButtons = tabletMask
            };
            return _last;
        }

        // Вычисляем давление до порога касания.
        double span = Math.Max(1.0, p.RawPressureMax - p.PressureMinRaw - p.ContactThreshold);
        double rawFactor = Math.Clamp((z - p.ContactThreshold) / span, 0.0, 1.0);
        double curve = p.Enabled ? Math.Pow(rawFactor, p.Gamma) : 0.5;
        int targetPressure = (int)Math.Round(curve * PressureMaximum);
        if (p.Enabled && rawFactor > 0.0)
            targetPressure = Math.Max(1, targetPressure);

        if (statusAware)
        {
            return ProcessStatusPen(report, nowMs, settings, screen, (int)z, targetPressure,
                penButtons, tabletMask, duplicate);
        }

        _touchFrames = 0;
        // Координаты и адаптивная стабилизация.
        var smoothPoint = TrackPosition(report.X, report.Y, settings, screen);
        int outX = smoothPoint.X;
        int outY = smoothPoint.Y;

        PenEventKind kind = PenEventKind.None;
        int outputPressure = 0;
        double factorForUi = 0.0;
        double smoothing = Math.Clamp(p.SmoothingPercent / 100.0 * 0.9, 0.0, 0.9);

        if (!_contact)
        {
            if (z >= p.ContactThreshold)
            {
                _contact = true;
                _releasePending = false;
                int initialPressure = Math.Max(1, targetPressure);
                _smoothedPressure = initialPressure;
                _lastPressure = initialPressure;
                outputPressure = initialPressure;
                factorForUi = curve;
                kind = PenEventKind.Down;
            }
            else
            {
                _hasSmoothPoint = true;
                _smoothedPressure = 0;
                _lastPressure = 1;
                kind = PenEventKind.Hover;
            }
        }
        else
        {
            int releaseThreshold = Math.Max(0, p.ContactThreshold - p.ReleaseHysteresis);
            if (z >= p.ContactThreshold)
            {
                _releasePending = false;
                _smoothedPressure += (Math.Max(1, targetPressure) - _smoothedPressure) * (1.0 - smoothing);
                _lastPressure = Math.Clamp((int)Math.Round(_smoothedPressure), 1, (int)PressureMaximum);
                outputPressure = _lastPressure;
                factorForUi = curve;
                kind = PenEventKind.Move;
            }
            else if (z >= releaseThreshold)
            {
                // Гистерезис: давление уже ниже порога касания, но контакт ещё держим.
                _releasePending = false;
                _lastPressure = Math.Max(1, _lastPressure);
                outputPressure = _lastPressure;
                factorForUi = Math.Max(0.001, (double)_lastPressure / PressureMaximum);
                kind = PenEventKind.Move;
            }
            else
            {
                if (!_releasePending)
                {
                    _releasePending = true;
                    _releaseSinceMs = nowMs;
                }
                if (nowMs - _releaseSinceMs >= p.ReleaseGraceMs)
                {
                    _contact = false;
                    _releasePending = false;
                    _inRange = false;
                    _smoothedPressure = 0;
                    _hasSmoothPoint = false;
                    _lastPressure = 1;
                    outputPressure = 0;
                    factorForUi = 0;
                    kind = PenEventKind.Up;
                }
                else
                {
                    // Короткий провал: удерживаем контакт и последнее давление.
                    outputPressure = Math.Max(1, _lastPressure);
                    factorForUi = Math.Max(0.001, (double)_lastPressure / PressureMaximum);
                    kind = PenEventKind.Move;
                }
            }
        }

        _last = new ProcessedPointer
        {
            Event = kind,
            IsPenReport = true,
            Duplicate = false,
            InRange = _inRange,
            InContact = _contact,
            Pressure = outputPressure,
            ScreenX = outX,
            ScreenY = outY,
            NormX = _smoothNormX,
            NormY = _smoothNormY,
            RawX = report.X,
            RawY = report.Y,
            RawPressure = report.RawPressure,
            RawZ = (int)z,
            PressureFactor = factorForUi,
            InTopArea = false,
            TopKeyIndex = -1,
            TopKeyPressed = false,
            PenButtons = penButtons,
            TabletButtons = tabletMask
        };
        return _last;
    }

    /// <summary>
    /// Проверка контакта T501 2024 по двум независимым признакам. Живая запись показала:
    /// • status=0x05 — надёжный старт лёгкого касания, даже если rawPressure высокий;
    /// • status=0x0a — наведение, но на глубоком нажатии встречается кратко;
    /// • status=0x0f — не «вне зоны»: бывает в воздухе и при самом сильном нажатии raw≈700;
    /// • давление в воздухе (до 698) перекрывает давление касания (до 1603).
    /// Поэтому новый контакт начинаем только по двум подряд 0x05, а уже начатый удерживаем
    /// по 0x05 ИЛИ по сильному давлению raw ≤ ContactRetentionRaw. Слабый/высокий raw
    /// в воздухе сам по себе никогда не начинает штрих. Отпускание ждёт ReleaseGraceMs
    /// и не тянет координаты наведения: во время grace позиция заморожена на последней
    /// точке касания. Так статус не рвёт глубокий штрих, а давление не рисует в воздухе.
    /// </summary>
    private ProcessedPointer ProcessStatusPen(
        RawReport report, long nowMs, AppSettings settings, ScreenInfo screen,
        int z, int targetPressure, int penButtons, int tabletMask, bool duplicate)
    {
        var p = settings.Pressure;
        bool plausibleCoordinates = report.X <= T501Protocol.AxisMaximum &&
                                    report.Y <= T501Protocol.AxisMaximum &&
                                    report.RawPressure > 0 && report.RawPressure <= 0x0FFF;

        if (!plausibleCoordinates)
            return ReleasePointer(report, z, penButtons, tabletMask, duplicate);

        bool explicitTouch = report.Status == T501Protocol.StatusTouch;
        bool pressureConfirmsContact = report.RawPressure <= p.ContactRetentionRaw;

        if (_contact)
        {
            // Уже начатый штрих не прерываем на переходе 0x05 → 0x0a/0x0f, пока
            // датчик подтверждает сильное нажатие. Обычный подъём: статус уже не
            // 0x05, а raw вырос выше порога удержания → ниже отпускание по grace.
            if (explicitTouch || pressureConfirmsContact)
            {
                _releasePending = false;
                _touchFrames = 0;
                var heldMovePoint = TrackPosition(report.X, report.Y, settings, screen);
                int heldTarget = Math.Max(1, targetPressure);
                double heldSmoothing = Math.Clamp(p.SmoothingPercent / 100.0 * 0.9, 0.0, 0.9);
                _smoothedPressure += (heldTarget - _smoothedPressure) * (1.0 - heldSmoothing);
                _lastPressure = Math.Clamp((int)Math.Round(_smoothedPressure), 1, (int)PressureMaximum);
                _last = new ProcessedPointer
                {
                    Event = PenEventKind.Move,
                    IsPenReport = true,
                    Duplicate = duplicate,
                    InRange = true,
                    InContact = true,
                    Pressure = _lastPressure,
                    PressureFactor = (double)_lastPressure / PressureMaximum,
                    ScreenX = heldMovePoint.X,
                    ScreenY = heldMovePoint.Y,
                    NormX = _smoothNormX,
                    NormY = _smoothNormY,
                    RawX = report.X,
                    RawY = report.Y,
                    RawPressure = report.RawPressure,
                    RawZ = z,
                    PenButtons = penButtons,
                    TabletButtons = tabletMask
                };
                return _last;
            }

            // Статус не 0x05 и давление уже не сильное: прекращаем слать Move,
            // но короткое окно grace защищает от одиночного ошибочного кадра.
            if (!_releasePending)
            {
                _releasePending = true;
                _releaseSinceMs = nowMs;
            }
            if (nowMs - _releaseSinceMs >= p.ReleaseGraceMs)
                return ReleasePointer(report, z, penButtons, tabletMask, duplicate);

            var held = _last;
            _last = new ProcessedPointer
            {
                Event = PenEventKind.None,
                IsPenReport = true,
                Duplicate = duplicate,
                InRange = _inRange,
                InContact = _contact,
                Pressure = Math.Max(1, _lastPressure),
                PressureFactor = Math.Max(0.001, (double)_lastPressure / PressureMaximum),
                ScreenX = held.ScreenX,
                ScreenY = held.ScreenY,
                NormX = held.NormX,
                NormY = held.NormY,
                RawX = report.X,
                RawY = report.Y,
                RawPressure = report.RawPressure,
                RawZ = z,
                PenButtons = penButtons,
                TabletButtons = tabletMask
            };
            return _last;
        }

        if (!explicitTouch)
        {
            // 0x0a и 0x0f без начатого касания — только наведение. Даже raw=698
            // (который бывает при глубоком нажатии) не начинает контакт сам по себе,
            // иначе низкое давление в воздухе снова рисовало бы точки.
            _touchFrames = 0;
            _releasePending = false;
            var hoverPoint = TrackPosition(report.X, report.Y, settings, screen);
            _smoothedPressure = 0;
            _lastPressure = 1;
            _last = new ProcessedPointer
            {
                Event = PenEventKind.Hover,
                IsPenReport = true,
                Duplicate = duplicate,
                InRange = true,
                InContact = false,
                Pressure = 0,
                ScreenX = hoverPoint.X,
                ScreenY = hoverPoint.Y,
                NormX = _smoothNormX,
                NormY = _smoothNormY,
                RawX = report.X,
                RawY = report.Y,
                RawPressure = report.RawPressure,
                RawZ = z,
                PenButtons = penButtons,
                TabletButtons = tabletMask
            };
            return _last;
        }

        // StatusTouch при отсутствии контакта. Второй подряд кадр обязателен:
        // одиночный 0x05 среди наведения не должен оставлять точку. Два кадра при
        // частоте ~250–300 Гц добавляют несколько миллисекунд и отсекают дребезг.
        _touchFrames++;
        if (!_contact && _touchFrames < 2)
        {
            _releasePending = false;
            var pendingPoint = TrackPosition(report.X, report.Y, settings, screen);
            _smoothedPressure = 0;
            _lastPressure = 1;
            _last = new ProcessedPointer
            {
                Event = PenEventKind.Hover,
                IsPenReport = true,
                Duplicate = duplicate,
                InRange = true,
                InContact = false,
                Pressure = 0,
                ScreenX = pendingPoint.X,
                ScreenY = pendingPoint.Y,
                NormX = _smoothNormX,
                NormY = _smoothNormY,
                RawX = report.X,
                RawY = report.Y,
                RawPressure = report.RawPressure,
                RawZ = z,
                PenButtons = penButtons,
                TabletButtons = tabletMask
            };
            return _last;
        }

        _releasePending = false;
        int pressureTarget = Math.Max(1, targetPressure);
        // Начало контакта всегда точное: не наследуем сглаживание наведения.
        _contact = true;
        _touchFrames = 0;
        _inRange = true;
        var downPoint = CoordinateMapper.Map(report.X, report.Y, settings.Area, screen);
        _smoothNormX = downPoint.U;
        _smoothNormY = downPoint.V;
        _hasSmoothPoint = true;
        _smoothedPressure = pressureTarget;
        _lastPressure = pressureTarget;
        double factor = targetPressure > 0
            ? Math.Min(1.0, targetPressure / PressureMaximum)
            : Math.Max(0.001, pressureTarget / PressureMaximum);
        _last = new ProcessedPointer
        {
            Event = PenEventKind.Down,
            IsPenReport = true,
            Duplicate = duplicate,
            InRange = true,
            InContact = true,
            Pressure = pressureTarget,
            PressureFactor = factor,
            ScreenX = downPoint.X,
            ScreenY = downPoint.Y,
            NormX = _smoothNormX,
            NormY = _smoothNormY,
            RawX = report.X,
            RawY = report.Y,
            RawPressure = report.RawPressure,
            RawZ = z,
            PenButtons = penButtons,
            TabletButtons = tabletMask
        };
        return _last;
    }

    /// <summary>Отпускание/некорректный пакет: прекращаем наведение и контакт, но кнопки сохраняем.</summary>
    private ProcessedPointer ReleasePointer(
        RawReport report, int z, int penButtons, int tabletMask, bool duplicate)
    {
        var previous = _last;
        bool hadPointer = _inRange || _contact;
        _inRange = false;
        _contact = false;
        _releasePending = false;
        _touchFrames = 0;
        _smoothedPressure = 0;
        _lastPressure = 1;
        _hasSmoothPoint = false;
        _last = new ProcessedPointer
        {
            Event = hadPointer ? PenEventKind.Up : PenEventKind.None,
            IsPenReport = true,
            Duplicate = duplicate,
            InRange = false,
            InContact = false,
            Pressure = 0,
            ScreenX = previous.ScreenX,
            ScreenY = previous.ScreenY,
            NormX = previous.NormX,
            NormY = previous.NormY,
            RawX = report.X,
            RawY = report.Y,
            RawPressure = report.RawPressure,
            RawZ = z,
            PenButtons = penButtons,
            TabletButtons = tabletMask
        };
        return _last;
    }

    /// <summary>Обновляет сглаженную позицию наведения и возвращает итоговый пиксель.</summary>
    private MappedPoint TrackPosition(int rawX, int rawY, AppSettings settings, ScreenInfo screen)
    {
        if (!_inRange)
        {
            _inRange = true;
            _hasSmoothPoint = false;
            _smoothNormX = 0;
            _smoothNormY = 0;
        }

        var p = settings.Pressure;
        var mapped = CoordinateMapper.Map(rawX, rawY, settings.Area, screen);
        double u = mapped.U;
        double v = mapped.V;
        if (p.Stabilization > 0 && _hasSmoothPoint)
        {
            double dxRaw = (u - _smoothNormX) * 4095.0;
            double dyRaw = (v - _smoothNormY) * 4095.0;
            double distance = Math.Sqrt(dxRaw * dxRaw + dyRaw * dyRaw);
            double speedFactor = 1.0 - Math.Clamp(distance / SpeedThresholdRawUnits, 0.0, 1.0);
            double alpha = Math.Clamp(p.Stabilization / 100.0 * 0.85 * speedFactor, 0.0, 0.9);
            _smoothNormX += (u - _smoothNormX) * (1.0 - alpha);
            _smoothNormY += (v - _smoothNormY) * (1.0 - alpha);
        }
        else
        {
            _smoothNormX = u;
            _smoothNormY = v;
            _hasSmoothPoint = true;
        }
        return MapNormalized(_smoothNormX, _smoothNormY, settings.Area, screen);
    }

    /// <summary>Принудительно отпускает перо (остановка, разрыв связи или таймаут потока отчётов).</summary>
    public ProcessedPointer ForceRelease()
    {
        bool hadPointer = _inRange;
        var last = _last;
        _lastReport = null;
        _inRange = false;
        _contact = false;
        _releasePending = false;
        _smoothedPressure = 0;
        _lastPressure = 1;
        _hasSmoothPoint = false;
        _touchFrames = 0;
        _last = new ProcessedPointer
        {
            Event = hadPointer ? PenEventKind.Up : PenEventKind.None,
            IsPenReport = last.IsPenReport,
            Duplicate = false,
            InRange = false,
            InContact = false,
            Pressure = 0,
            ScreenX = last.ScreenX,
            ScreenY = last.ScreenY,
            NormX = last.NormX,
            NormY = last.NormY,
            RawX = last.RawX,
            RawY = last.RawY,
            RawPressure = last.RawPressure,
            RawZ = last.RawZ,
            InTopArea = last.InTopArea,
            TopKeyIndex = last.TopKeyIndex >= 0 ? last.TopKeyIndex : -1,
            TopKeyPressed = false,
            PenButtons = last.PenButtons,
            TabletButtons = last.TabletButtons
        };
        return _last;
    }

    private static MappedPoint MapNormalized(double u, double v, AreaSettings area, ScreenInfo screen)
    {
        // CoordinateMapper already applies orientation. To avoid applying it twice we
        // replicate only the final screen/fit step here.
        double left = screen.Left;
        double top = screen.Top;
        double width = Math.Max(1, screen.Width);
        double height = Math.Max(1, screen.Height);
        int rotation = ((area.Rotation % 360) + 360) % 360;
        if (area.KeepAspectRatio)
        {
            bool transposed = area.SwapAxes ^ (rotation is 90 or 270);
            double aspect = area.ActiveAspect;
            if (transposed && aspect > 0.0001)
                aspect = 1.0 / aspect;
            double targetAspect = width / height;
            if (aspect > targetAspect)
            {
                double fittedHeight = width / aspect;
                top += (height - fittedHeight) / 2.0;
                height = fittedHeight;
            }
            else
            {
                double fittedWidth = height * aspect;
                left += (width - fittedWidth) / 2.0;
                width = fittedWidth;
            }
        }
        int px = (int)Math.Round(left + Math.Clamp(u, 0.0, 1.0) * (width - 1.0));
        int py = (int)Math.Round(top + Math.Clamp(v, 0.0, 1.0) * (height - 1.0));
        return new MappedPoint(u, v, px, py);
    }
}
