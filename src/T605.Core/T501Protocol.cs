namespace T605.Core;

/// <summary>
/// Разобранный 64-байтный HID-отчёт T501/T605 в «полноэкранном» режиме.
/// Поля соответствуют открытому протоколу Gotop/SZ PENG YI 08F2:6811.
/// </summary>
public readonly record struct RawReport(
    ushort X,
    ushort Y,
    ushort RawPressure,
    byte PenButtonRaw,
    ushort AuxKeysRaw,
    bool IsPenReport,
    byte Status = 0)
{
    public int RawZ(int rawPressureMax) => rawPressureMax - RawPressure;
}

public static class T501Protocol
{
    public const int VendorId = 0x08F2;
    public const int ProductId = 0x6811;
    public const int FullReportLength = 64;
    public const int FullReportId = 0x06;
    public const int ModeFeatureReportId = 0x08;
    public const ushort AuxIdle = 0xFF33;
    public const int AxisMaximum = 4095;

    // Байт 10 отчёта 0x06 — НЕ датчик касания. Контролируемая запись T501 2024:
    // 0x05 — близкая зона (приходит при raw≈1584 ещё в воздухе и держится после
    // подъёма); 0x0a — наведение; 0x0f — бывает и в воздухе, и при глубоком нажатии
    // raw≈700. Статус используем для распознавания пакетов и кнопок, но контакт
    // определяем калиброванным давлением с гистерезисом в PenPipeline.
    public const byte StatusUnknown = 0x00;
    public const byte StatusNearSurface = 0x05;
    public const byte StatusHover = 0x0A;
    public const byte StatusFlagged = 0x0F;

    public static bool IsKnownPenStatus(byte status) =>
        status is StatusNearSurface or StatusHover or StatusFlagged;

    /// <summary>Позиции десяти верхних сенсорных клавиш по оси X.</summary>
    public static readonly int[] TopKeyX = [201, 610, 1019, 1428, 1837, 2246, 2655, 3064, 3473, 3882];
    public const int TopAreaYThreshold = 61200;

    /// <summary>
    /// Последовательность feature-отчётов, включающая полную рабочую область.
    /// Для старых прошивок достаточно второго отчёта; первые два безопасны и на них тоже работают.
    /// </summary>
    public static readonly byte[][] FullModeReports =
    [
        [0x08, 0x04, 0x1D, 0x01, 0xFF, 0xFF, 0x06, 0x2E],
        [0x08, 0x03, 0x00, 0xFF, 0xF0, 0x00, 0xFF, 0xF0],
        [0x08, 0x06, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x08, 0x03, 0x00, 0xFF, 0xF0, 0x00, 0xFF, 0xF0]
    ];

    // Бит сырого 16-битного значения -> номер физической клавиши (0..11).
    // Таблица соответствует T501 2024 / T501 1060 Plus: idle = 0xFF33.
    private static readonly (int Bit, int Index)[] KeyBits =
    [
        (1, 0),   // E
        (4, 1),   // B
        (15, 2),  // Ctrl −
        (0, 3),   // Ctrl +
        (14, 4),  // [
        (5, 5),   // ]
        (13, 6),  // ↑
        (8, 7),   // Tab
        (12, 8),  // ↓
        (9, 9),   // Space
        (11, 10), // Ctrl
        (10, 11)  // Alt
    ];

    public static bool TryParse(ReadOnlySpan<byte> data, out RawReport report)
    {
        report = default;
        if (data.Length < 13 || data[0] != FullReportId)
            return false;

        ushort x = (ushort)((data[1] << 8) | data[2]);
        ushort y = (ushort)((data[3] << 8) | data[4]);
        ushort pressure = (ushort)((data[5] << 8) | data[6]);
        byte penButtons = data[9];
        byte status = data[10];
        ushort aux = (ushort)((data[11] << 8) | data[12]);

        // T501 2024 ставит в Y бит 0x8000 у самого верхнего края (флаг верхнего поля).
        // Это не координата: без маски 32768 + Y превращается в 32768…36863 и курсор
        // прижимается к НИЖНЕМУ краю. Верхнюю мультимедиа-полосу (Y > 61200, обычно
        // 0xF0xx) не маскируем: это отдельный диапазон, а не флаг.
        if (!IsTopArea(y) && (y & 0x8000) != 0)
            y = (ushort)(y & 0x7FFF);

        // Байт 10 — состояние пера; его значения не равны «касание/не касание».
        // Старший байт давления НЕЛЬЗЯ использовать как признак пера: при сильном
        // нажатии T501 давление падает ниже 0x0300 (в живой записи 698…730), и
        // старый фильтр 0x03..0x07 выбрасывал самый сильный участок штриха (55 кадров).
        // Для старых прошивок без известного статуса оставляем эвристический fallback.
        bool isPen = IsKnownPenStatus(status) || data[5] is >= 0x03 and <= 0x07;
        report = new RawReport(x, y, pressure, penButtons, aux, isPen, status);
        return true;
    }

    /// <summary>Возвращает маску нажатых физических клавиш (бит N = клавиша N).</summary>
    public static int DecodeTabletButtons(ushort raw)
    {
        // У T501 2024 биты 6 и 7 всегда нулевые; всё остальное — активный низкий уровень.
        if ((raw & 0x00C0) != 0)
            return 0;
        int active = raw ^ AuxIdle;
        int mask = 0;
        foreach (var (bit, index) in KeyBits)
        {
            if ((active & (1 << bit)) != 0)
                mask |= 1 << index;
        }
        return mask;
    }

    /// <summary>Бит 0 — кнопка 4 (ближняя), бит 1 — кнопка 6 (дальняя).</summary>
    public static int DecodePenButtons(byte raw) => raw switch
    {
        4 => 1,
        6 => 2,
        _ => 0
    };

    public static int DecodeTopKeyIndex(int x)
    {
        int best = -1;
        int bestDist = int.MaxValue;
        for (int i = 0; i < TopKeyX.Length; i++)
        {
            int d = Math.Abs(x - TopKeyX[i]);
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
            }
        }
        return bestDist <= 110 ? best : -1;
    }

    public static bool IsTopArea(int y) => y > TopAreaYThreshold;
}
