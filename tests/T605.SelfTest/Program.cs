using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using T605.Core;
using T605.Driver.Hid;
using T605.Driver.Input;
using T605.Driver.Services;

namespace T605.SelfTest;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly ScreenInfo TestScreen = new("TEST", "Test 1920x1080", 0, 0, 1920, 1080, true);
    private static readonly ScreenInfo ScreenWithOffset = new("TEST2", "Test 2560x1440 at -1920", -1920, 0, 2560, 1440, false);

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        int recordIndex = Array.FindIndex(args, a => a.Equals("--record", StringComparison.OrdinalIgnoreCase));
        if (recordIndex >= 0)
            return RecordRaw(args, recordIndex);
        int replayIndex = Array.FindIndex(args, a => a.Equals("--replay", StringComparison.OrdinalIgnoreCase));
        if (replayIndex >= 0)
            return ReplayRaw(args, replayIndex);
        bool runAll = args.Contains("--all", StringComparer.OrdinalIgnoreCase);
        bool live = runAll || args.Contains("--live", StringComparer.OrdinalIgnoreCase);
        bool input = runAll || args.Contains("--input", StringComparer.OrdinalIgnoreCase);

        Console.WriteLine("T605 Studio self-test");
        Console.WriteLine("=====================");
        Run("Протокол T501", TestProtocol);
        Run("Координаты и ориентация", TestMapping);
        Run("Давление и антидребезг", TestPressure);
        Run("Статус пера T501 2024 (0x05/0x0a/0x0f)", TestStatusContact);
        Run("Защита от разрывов и таймауты", TestTearProtection);
        Run("Антидребезг боковых кнопок пера", TestPenButtonStabilizer);
        Run("Верхняя панель и дубликаты", TestTopAreaAndDuplicates);
        Run("Стабилизация и кривая", TestSmoothingAndGamma);
        Run("Синтаксис действий", TestShortcuts);
        Run("Настройки JSON", TestSettings);
        Run("Запись сырого HID в CSV", TestRawCaptureFile);
        Run("Действия кнопок (таблица)", TestActionTable);

        if (live)
            Run("Живой HID 08F2:6811", TestLiveHid);
        if (input)
        {
            try
            {
                TestInputInjection();
            }
            catch (Exception ex)
            {
                Fail("живой тест ввода: исключение " + ex);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"ИТОГО: {_passed} успешно, {_failed} ошибок.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        Console.WriteLine();
        Console.WriteLine($"── {name} ──");
        try { test(); }
        catch (Exception ex) { Fail("необработанное исключение: " + ex); }
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else Fail(name);
    }

    private static void Fail(string name)
    {
        _failed++;
        Console.WriteLine("  FAIL  " + name);
    }

    private static void Near(double actual, double expected, double eps, string name) =>
        Check(Math.Abs(actual - expected) <= eps, $"{name} (получено {actual:0.###}, ожидалось {expected:0.###})");

    // ───────────────────────── протокол ─────────────────────────

    private static byte[] Packet(ushort x, ushort y, ushort rawPressure, byte penButton = 2, ushort aux = 0xFF33, byte status = 0)
    {
        var b = new byte[64];
        b[0] = 0x06;
        b[1] = (byte)(x >> 8); b[2] = (byte)x;
        b[3] = (byte)(y >> 8); b[4] = (byte)y;
        b[5] = (byte)(rawPressure >> 8); b[6] = (byte)rawPressure;
        b[10] = status;
        b[9] = penButton;
        b[11] = (byte)(aux >> 8); b[12] = (byte)aux;
        return b;
    }

    private static void TestProtocol()
    {
        var bytes = Packet(0x1234, 0x0ABC, 0x0456, 4, 0xFF31);
        Check(T501Protocol.TryParse(bytes, out var r), "валидный 64-байтный отчёт разбирается");
        Check(r.X == 0x1234 && r.Y == 0x0ABC, "X/Y читаются big-endian");
        Check(r.RawPressure == 0x0456 && r.PenButtonRaw == 4 && r.AuxKeysRaw == 0xFF31, "давление, кнопка пера и клавиши");
        Check(r.IsPenReport, "отчёт с давлением помечен как перо");
        var zero = Packet(0, 0, 0);
        Check(T501Protocol.TryParse(zero, out var z) && !z.IsPenReport, "пакет без давления не превращается в перо (0,0)");
        bytes[0] = 0x05;
        Check(!T501Protocol.TryParse(bytes, out _), "чужой report ID отвергается");
        Check(!T501Protocol.TryParse(bytes.AsSpan(0, 10), out _), "короткий пакет отвергается");

        // Живые пакеты T501 2024: байт 10 — состояние пера, а не производная давления.
        var hoverRaw = Convert.FromHexString("060B2907570599062E020AFF33AB5500000000000000000000000000000000000000000000000000000000000000000000000000");
        Check(T501Protocol.TryParse(hoverRaw, out var hr) && hr.Status == T501Protocol.StatusHover && hr.RawPressure == 1433,
            "живой пакет наведения: status=0x0a, rawPressure=1433");
        Check(hr.IsPenReport, "живой пакет наведения распознан как перо");
        var touchRaw = Convert.FromHexString("0607B80B590641062E0205FF33521000000000000000000000000000000000000000000000000000000000000000000000000000");
        Check(T501Protocol.TryParse(touchRaw, out var tr) && tr.Status == T501Protocol.StatusTouch && tr.RawPressure == 1601,
            "живой пакет касания: status=0x05, rawPressure=1601");
        Check(tr.IsPenReport && tr.X == 0x07B8 && tr.Y == 0x0B59, "касание не отбрасывается из-за высокого rawPressure");
        var flaggedRaw = Convert.FromHexString("060A7C0730064A062E020FFF33AB550000000000000000000000000000000000000000000000000000000000000000000000000000");
        Check(T501Protocol.TryParse(flaggedRaw, out var fr0) && fr0.Status == T501Protocol.StatusFlagged,
            "живой пакет с неоднозначным status=0x0f разбирается");
        Check(fr0.IsPenReport, "пакет 0x0f доносит кнопки и статус");

        var strong = Packet(100, 100, 0x02DA, status: T501Protocol.StatusTouch);
        Check(T501Protocol.TryParse(strong, out var sr) && sr.IsPenReport && sr.RawPressure == 730,
            "сильное нажатие 730 (старший байт 0x02) не выбрасывается: статус важнее эвристики");
        var service = Packet(0, 0, 0, status: T501Protocol.StatusUnknown);
        Check(T501Protocol.TryParse(service, out var sv) && !sv.IsPenReport, "нулевой служебный пакет без статуса — не перо");

        var flagged = Packet(0x00C8, 0x8039, 0x06A8, status: T501Protocol.StatusHover);
        Check(T501Protocol.TryParse(flagged, out var fr) && fr.Y == 0x0039,
            "Y с флагом 0x8000 (верхнее поле) маскируется до реальной координаты 57");
        var strip = Packet(610, 0xF0C8, 0x06A8, status: T501Protocol.StatusHover);
        Check(T501Protocol.TryParse(strip, out var sp) && sp.Y == 0xF0C8 && T501Protocol.IsTopArea(sp.Y),
            "верхняя мультимедиа-полоса 0xF0xx не маскируется");

        var pairs = new (int Bit, int Index)[]
        {
            (1, 0), (4, 1), (15, 2), (0, 3), (14, 4), (5, 5),
            (13, 6), (8, 7), (12, 8), (9, 9), (11, 10), (10, 11)
        };
        foreach (var (bit, index) in pairs)
        {
            ushort raw = (ushort)(0xFF33 ^ (1 << bit));
            Check(T501Protocol.DecodeTabletButtons(raw) == (1 << index), $"клавиша {index} ↔ бит {bit}");
        }
        Check(T501Protocol.DecodeTabletButtons(0xFF33) == 0, "idle 0xFF33 — ничего не нажато");
        Check(T501Protocol.DecodeTabletButtons((ushort)(0xFF33 ^ (1 << 1) ^ (1 << 13))) == ((1 << 0) | (1 << 6)), "две клавиши одновременно");
        Check(T501Protocol.DecodeTabletButtons(0xFFFF) == 0, "шумной пакет 0xFFFF игнорируется");
        Check(T501Protocol.DecodePenButtons(4) == 1 && T501Protocol.DecodePenButtons(6) == 2 && T501Protocol.DecodePenButtons(2) == 0, "боковые кнопки 4/6/2");
        Check(T501Protocol.DecodeTopKeyIndex(610) == 1 && T501Protocol.DecodeTopKeyIndex(3882) == 9, "позиции верхних клавиш");
        Check(T501Protocol.DecodeTopKeyIndex(450) == -1, "позиция вне верхних клавиш игнорируется");
        Check(T501Protocol.IsTopArea(61201) && !T501Protocol.IsTopArea(61200), "граница мультимедиа-зоны Y > 61200");
        Check(T501Protocol.FullModeReports.Length == 4 && T501Protocol.FullModeReports[0][0] == 0x08, "последовательность full-mode отчётов");
    }

    // ───────────────────────── геометрия ─────────────────────────

    private static void TestMapping()
    {
        var a = new AreaSettings();
        var p00 = CoordinateMapper.Map(0, 0, a, TestScreen);
        var p11 = CoordinateMapper.Map(4095, 4095, a, TestScreen);
        var pc = CoordinateMapper.Map(2048, 2048, a, TestScreen);
        Check(p00.X == 0 && p00.Y == 0, "верхний левый угол -> (0,0)");
        Check(p11.X == 1919 && p11.Y == 1079, "нижний правый угол -> (1919,1079)");
        Near(pc.X, 960, 1, "центр X"); Near(pc.Y, 540, 1, "центр Y");

        a.InvertX = true;
        Check(CoordinateMapper.Map(0, 0, a, TestScreen).X == 1919, "отражение X");
        a.InvertX = false; a.InvertY = true;
        Check(CoordinateMapper.Map(0, 0, a, TestScreen).Y == 1079, "отражение Y");
        a.InvertY = false;

        a.Rotation = 90;
        var r90 = CoordinateMapper.Map(4095, 0, a, TestScreen);
        Check(r90.X == 0 && r90.Y == 0, "поворот 90°: верхняя правая точка -> верхний левый угол");
        var r90c = CoordinateMapper.Map(2048, 2048, a, TestScreen);
        Near(r90c.X, 960, 1, "поворот 90° центр X"); Near(r90c.Y, 540, 1, "поворот 90° центр Y");
        a.Rotation = 180;
        var r180 = CoordinateMapper.Map(0, 0, a, TestScreen);
        Check(r180.X == 1919 && r180.Y == 1079, "поворот 180°: (0,0) -> (1919,1079)");
        a.Rotation = 270;
        var r270 = CoordinateMapper.Map(0, 0, a, TestScreen);
        Check(r270.X == 1919 && r270.Y == 0, "поворот 270°: (0,0) -> верхний правый угол");
        a.Rotation = 0;

        a.Left = 1000; a.Top = 500; a.Right = 3000; a.Bottom = 3500;
        Check(CoordinateMapper.Map(0, 0, a, TestScreen).X == 0, "сырое X ниже области прижимается к левому краю");
        Check(CoordinateMapper.Map(4095, 4095, a, TestScreen).X == 1919, "сырое X выше области прижимается к правому краю");
        var q1 = CoordinateMapper.Map(1500, 2000, a, TestScreen);
        Near(q1.U, 0.25, 0.001, "доля U внутри обрезанной области"); Near(q1.V, 0.5, 0.001, "доля V внутри обрезанной области");

        var full = new AreaSettings { KeepAspectRatio = true, ActiveAspect = 2.0 };
        var aspectTop = CoordinateMapper.Map(0, 0, full, TestScreen);
        var aspectBottom = CoordinateMapper.Map(4095, 4095, full, TestScreen);
        Check(aspectTop.X == 0 && aspectTop.Y == 60, "aspect-fit: верхний край с полем 60 px");
        Check(aspectBottom.X == 1919 && aspectBottom.Y == 1019, "aspect-fit: нижний край с полем 60 px");
        Check(CoordinateMapper.Map(2048, 2048, full, TestScreen).X == 960, "aspect-fit: центр X");
        full.Rotation = 90;
        var tallLeft = CoordinateMapper.Map(4095, 0, full, TestScreen);
        Check(tallLeft.X == 690 && tallLeft.Y == 0, "aspect-fit после поворота 90°: узкая область по центру");
        full.Rotation = 0;

        var swap = new AreaSettings { SwapAxes = true };
        var sw = CoordinateMapper.Map(1000, 3000, swap, TestScreen);
        Near(sw.U, 3000 / 4095.0, 0.001, "SwapAxes переставляет U/V");
        var off = CoordinateMapper.Map(0, 0, new AreaSettings(), ScreenWithOffset);
        Check(off.X == -1920 && off.Y == 0, "монитор с отрицательной координатой (слева)");
        var offEnd = CoordinateMapper.Map(4095, 4095, new AreaSettings(), ScreenWithOffset);
        Check(offEnd.X == 639 && offEnd.Y == 1439, "правый нижний угол второго монитора");
    }

    // ───────────────────────── давление ─────────────────────────

    private static RawReport Pen(int x, int y, double z, byte penButton = 2, ushort aux = 0xFF33, byte status = 0)
    {
        int raw = (int)Math.Round(1700 - z);
        return new RawReport((ushort)x, (ushort)y, (ushort)Math.Clamp(raw, 0, 65535), penButton, aux, true, status);
    }

    private static AppSettings Fresh() => AppSettings.CreateDefault();

    private static void TestPressure()
    {
        var s = Fresh();
        var pipe = new PenPipeline();
        var hover = pipe.Process(Pen(2048, 2048, 30), 0, s, TestScreen);
        Check(hover.Event == PenEventKind.Hover && hover.InRange && !hover.InContact && hover.Pressure == 0, "наведение: Hover без контакта");
        var before = pipe.Process(Pen(2050, 2050, 40), 10, s, TestScreen);
        Check(before.Event == PenEventKind.Hover && !before.InContact, "ниже порога касания контакта нет");
        var down = pipe.Process(Pen(2060, 2060, 60), 20, s, TestScreen);
        Check(down.Event == PenEventKind.Down && down.InContact && down.Pressure > 0, "переход порога: Down и ненулевое давление");
        Check(down.Pressure < 64, "у самого порога давление маленькое");
        // T501 2024: RawZero=1700, максимум силы при raw=1250, порог Z=50.
        // Рабочий диапазон 50…450; Z=250 — середина хода → около 512 из 1024.
        var move = pipe.Process(Pen(2070, 2070, 250), 30, s, TestScreen);
        Check(move.Event == PenEventKind.Move && move.Pressure > 500 && move.Pressure < 524, $"середина хода даёт ~512 (есть {move.Pressure})");
        int held = move.Pressure;
        var hyst = pipe.Process(Pen(2080, 2080, 30), 40, s, TestScreen);
        Check(hyst.Event == PenEventKind.Move && hyst.InContact && hyst.Pressure == held, "гистерезис: Z=30 ещё удерживает контакт и давление");
        var below = pipe.Process(Pen(2090, 2090, 15), 100, s, TestScreen);
        Check(below.Event == PenEventKind.Move && below.InContact, "ниже порога отпускания: короткий провал удерживается");
        var still = pipe.Process(Pen(2091, 2091, 10), 120, s, TestScreen);
        Check(still.Event == PenEventKind.Move && still.InContact, "в пределах grace-окна контакт ещё жив");
        var up = pipe.Process(Pen(2092, 2092, 5), 125, s, TestScreen);
        Check(up.Event == PenEventKind.Up && !up.InContact && !up.InRange && up.Pressure == 0, "после grace-окна приходит один Up");
        var next = pipe.Process(Pen(2093, 2093, 30), 140, s, TestScreen);
        Check(next.Event == PenEventKind.Hover && next.InRange, "после Up перо снова может навестись");

        // Восстановление внутри grace-окна не должно давать Up.
        var pipe2 = new PenPipeline();
        pipe2.Process(Pen(2000, 2000, 60), 0, s, TestScreen);
        var dip = pipe2.Process(Pen(2010, 2000, 15), 10, s, TestScreen);
        var recover = pipe2.Process(Pen(2020, 2000, 70), 20, s, TestScreen);
        Check(dip.Event == PenEventKind.Move && recover.Event == PenEventKind.Move && recover.InContact, "возврат давления внутри grace отменяет отпускание");
        var dip2 = pipe2.Process(Pen(2030, 2000, 10), 30, s, TestScreen);
        var rec2 = pipe2.Process(Pen(2040, 2000, 350), 40, s, TestScreen);
        Check(dip2.InContact && rec2.InContact && rec2.Pressure > 100, "повторный короткий провал не рвёт штрих");
        var stay = pipe2.Process(Pen(2040, 2000, 350), 1000, s, TestScreen);
        Check(stay.Duplicate, "идентичный пакет помечается дубликатом");
        var stay2 = pipe2.Process(Pen(2050, 2000, 350), 1000, s, TestScreen);
        Check(stay2.InContact, "без провала контакт сохраняется сколь угодно долго");

        // Ручное принудительное отпускание.
        var forced = pipe2.ForceRelease();
        Check(forced.Event == PenEventKind.Up && !forced.InContact, "ForceRelease поднимает перо");
        var after = pipe2.Process(Pen(2050, 2000, 350), 1100, s, TestScreen);
        Check(after.Event == PenEventKind.Down, "после ForceRelease новое касание снова Down");

        // Ровно на пороге давление не должно быть нулевым.
        var edge = new PenPipeline();
        edge.Process(Pen(100, 100, 30), 0, s, TestScreen);
        var atThreshold = edge.Process(Pen(100, 100, 50), 10, s, TestScreen);
        Check(atThreshold.Event == PenEventKind.Down && atThreshold.InContact && atThreshold.Pressure >= 1, "касание ровно на пороге даёт давление >= 1");

        // Отключение давления — фиксированные 50 %.
        var noPressure = Fresh(); noPressure.Pressure.Enabled = false;
        var np = new PenPipeline();
        var npDown = np.Process(Pen(500, 500, 800), 0, noPressure, TestScreen);
        Check(npDown.Event == PenEventKind.Down && npDown.Pressure == 512, "Enabled=false даёт фиксированные 50 % (512)");
    }

    private static void TestStatusContact()
    {
        var s = Fresh();

        // 1. Реальный баг: давление в воздухе может быть «ниже порога», но status=0x0a.
        //    Старый код по одному Z делал Down в верхней точке, пока перо ещё в воздухе.
        var hoverPipe = new PenPipeline();
        var hover = hoverPipe.Process(Pen(1000, 1800, 440, status: T501Protocol.StatusHover), 0, s, TestScreen);
        Check(hover.Event == PenEventKind.Hover && !hover.InContact && hover.Pressure == 0,
            "status 0x0a + высокое давление: это Hover, а не Down в воздухе");
        for (int i = 1; i <= 12; i++)
        {
            var h = hoverPipe.Process(Pen(1000 + i * 3, 1800 - i, 430 - i * 11, status: T501Protocol.StatusHover), i * 3, s, TestScreen);
            Check(!h.InContact && h.Event == PenEventKind.Hover && h.Pressure == 0,
                $"наведение {i}: колебания давления не создают касание");
        }

        // 2. Реальное лёгкое касание: status=0x05, rawPressure=1601 (Z=99).
        //    Первый кадр — подтверждение, второй подряд — Down.
        var p = new PenPipeline();
        p.Process(Pen(1000, 1800, 430, status: T501Protocol.StatusHover), 90, s, TestScreen);
        var touch1 = p.Process(Pen(1200, 1800, 90, status: T501Protocol.StatusTouch), 100, s, TestScreen);
        Check(touch1.Event == PenEventKind.Hover && !touch1.InContact && touch1.Pressure == 0,
            "первый одиночный статус 0x05 ещё не начинает штрих");
        var touch2 = p.Process(Pen(1200, 1800, 90, status: T501Protocol.StatusTouch), 103, s, TestScreen);
        Check(touch2.Event == PenEventKind.Down && touch2.InContact && touch2.Pressure > 0,
            "два кадра status 0x05: Down при лёгком касании, даже если Z ниже старого порога");
        Check(touch2.Pressure > 50 && touch2.Pressure < 160, $"лёгкое касание raw=1601 даёт разумное давление (есть {touch2.Pressure})");

        // 3. В контакте status=0x05 главнее давления: даже Z=5 (почти «ноль силы») не рвёт штрих.
        var lowForce = p.Process(Pen(1210, 1800, 5, status: T501Protocol.StatusTouch), 106, s, TestScreen);
        Check(lowForce.Event == PenEventKind.Move && lowForce.InContact && lowForce.Pressure >= 1,
            "status 0x05 при Z=5 остаётся контактом с минимальным давлением 1");

        // 4. Подъём: status сменился на 0x0a. Пока идёт grace, координаты заморожены на
        //    последней точке касания; перо в воздухе не тянет штрих вверх/в сторону.
        var frozen = p.Last;
        var lift1 = p.Process(Pen(1700, 2500, 150, status: T501Protocol.StatusHover), 110, s, TestScreen);
        Check(lift1.InContact && lift1.Event == PenEventKind.None,
            "первый кадр подъёма только запускает grace, Move не отправляется");
        Check(lift1.ScreenX == frozen.ScreenX && lift1.ScreenY == frozen.ScreenY,
            "во время grace координаты заморожены на последней точке касания");
        var lift2 = p.Process(Pen(1750, 2600, 160, status: T501Protocol.StatusHover), 120, s, TestScreen);
        Check(lift2.InContact && lift2.Event == PenEventKind.None && lift2.ScreenY == frozen.ScreenY,
            "внутри grace контакт ещё жив, но позиция не следует за наведением");
        var lift3 = p.Process(Pen(1780, 2700, 170, status: T501Protocol.StatusHover), 135, s, TestScreen);
        Check(lift3.Event == PenEventKind.Up && !lift3.InContact && !lift3.InRange,
            "после grace приходит один Up");
        Check(lift3.ScreenX == frozen.ScreenX && lift3.ScreenY == frozen.ScreenY,
            "Up отправляется в последней точке касания, а не в воздухе");
        var afterLift = p.Process(Pen(1800, 2800, 180, status: T501Protocol.StatusHover), 138, s, TestScreen);
        Check(afterLift.Event == PenEventKind.Hover && afterLift.InRange && !afterLift.InContact && afterLift.ScreenY > frozen.ScreenY,
            "после Up наведение снова свободно следует за пером");

        // 5. Одиночный ошибочный 0x05 среди наведения не должен оставить точку.
        var flick = new PenPipeline();
        flick.Process(Pen(1000, 1000, 440, status: T501Protocol.StatusHover), 0, s, TestScreen);
        var odd = flick.Process(Pen(1010, 1000, 90, status: T501Protocol.StatusTouch), 10, s, TestScreen);
        var back = flick.Process(Pen(1020, 1000, 440, status: T501Protocol.StatusHover), 13, s, TestScreen);
        Check(!odd.InContact && back.Event == PenEventKind.Hover && !back.InContact,
            "одиночный кадр status 0x05 среди 0x0a проглатывается");
        var nice1 = flick.Process(Pen(1030, 1000, 90, status: T501Protocol.StatusTouch), 20, s, TestScreen);
        var nice2 = flick.Process(Pen(1035, 1000, 90, status: T501Protocol.StatusTouch), 23, s, TestScreen);
        Check(!nice1.InContact && nice2.Event == PenEventKind.Down && nice2.InContact,
            "после шумного кадра два подряд 0x05 снова надёжно начинают штрих");

        // 6. Глубокое нажатие из живой записи 24.12.2026: 0x05 → 0x0a → 0x0f при
        //    падении raw 1587→1361→698→1559→1561. Это ОДИН непрерывный штрих:
        //    одних 0x0f/0x0a мало для отпускания, пока raw ≤ ContactRetentionRaw.
        var deep = new PenPipeline();
        deep.Process(Pen(2201, 2340, 120, status: T501Protocol.StatusTouch), 0, s, TestScreen);
        deep.Process(Pen(2201, 2340, 125, status: T501Protocol.StatusTouch), 3, s, TestScreen);
        var deepStart = deep.Process(Pen(2201, 2341, 339, status: T501Protocol.StatusHover), 6, s, TestScreen);
        Check(deepStart.Event == PenEventKind.Move && deepStart.InContact && deepStart.Pressure > 0,
            "status 0x0a при raw=1361 (≤ порога удержания 1400) не рвёт уже начатый штрих");
        var deepHard = deep.Process(new RawReport(2201, 2355, 698, 2, 0xFF31, true, T501Protocol.StatusFlagged), 9, s, TestScreen);
        Check(deepHard.Event == PenEventKind.Move && deepHard.InContact && deepHard.Pressure > 950,
            "status 0x0f при глубоком нажатии raw=698 продолжает штрих и даёт давление >950");
        var deepReturn = deep.Process(Pen(2201, 2342, 141, status: T501Protocol.StatusTouch), 12, s, TestScreen);
        Check(deepReturn.Event == PenEventKind.Move && deepReturn.InContact,
            "возврат status 0x05 при raw=1559 продолжает тот же штрих");
        var deepLift1 = deep.Process(Pen(2221, 2386, 139, status: T501Protocol.StatusFlagged), 15, s, TestScreen);
        Check(deepLift1.Event == PenEventKind.None && deepLift1.InContact,
            "настоящий подъём raw=1561 > 1400 начинает grace без разрыва");
        var deepLift2 = deep.Process(Pen(2223, 2387, 133, status: T501Protocol.StatusFlagged), 39, s, TestScreen);
        Check(deepLift2.Event == PenEventKind.Up && !deepLift2.InContact,
            "после grace приходит один Up");
        var deepAir = deep.Process(new RawReport(2223, 2387, 698, 2, 0xFF33, true, T501Protocol.StatusFlagged), 42, s, TestScreen);
        Check(deepAir.Event == PenEventKind.Hover && !deepAir.InContact && deepAir.Pressure == 0,
            "status 0x0f с raw=698 без начатого 0x05 — наведение, а не самопроизвольный Down");

        // 7. 0x0f в воздухе (сырой высокий) не выводит из наведения и не шлёт лишний Up.
        var far = new PenPipeline();
        far.Process(Pen(1000, 1800, 440, status: T501Protocol.StatusHover), 0, s, TestScreen);
        var farFlag = far.Process(Pen(1010, 1800, 450, status: T501Protocol.StatusFlagged), 3, s, TestScreen);
        Check(farFlag.Event == PenEventKind.Hover && farFlag.InRange && !farFlag.InContact,
            "status 0x0f в воздухе остаётся наведением без ложного Up/Down");

        // 8. Живой пакет сильного нажатия: raw=730 (0x02DA), status=0x05. Старый фильтр
        //    по старшему байту 0x03..0x07 выбрасывал такие кадры как «не перо».
        var hard = new PenPipeline();
        hard.Process(Pen(1200, 1800, 440, status: T501Protocol.StatusHover), 0, s, TestScreen);
        var hardReport = new RawReport(1200, 1800, 0x02DA, 2, 0xFF33, true, T501Protocol.StatusTouch);
        hard.Process(hardReport, 3, s, TestScreen);
        var hardDown = hard.Process(hardReport, 6, s, TestScreen);
        Check(hardDown.Event == PenEventKind.Down && hardDown.InContact && hardDown.Pressure > 800,
            "status 0x05 принимает сильное нажатие raw=730 (старший байт 0x02), давление >800");

        // 9. Битые координаты при статусе касания не должны телепортировать перо.
        var bad = new PenPipeline();
        bad.Process(Pen(1000, 1000, 440, status: T501Protocol.StatusHover), 0, s, TestScreen);
        var invalid = bad.Process(Pen(9000, 1000, 90, status: T501Protocol.StatusTouch), 3, s, TestScreen);
        Check(!invalid.InContact && invalid.Event == PenEventKind.Up,
            "координата вне 0…4095 при 0x05 отклоняется, а не прижимается к краю экрана");
    }

    private static void TestTearProtection()
    {
        var s = Fresh();
        // Многократный дребезг у порога.
        var p = new PenPipeline();
        p.Process(Pen(1000, 1000, 30), 0, s, TestScreen);
        p.Process(Pen(1000, 1000, 120), 10, s, TestScreen);
        int downs = 0, ups = 0, moves = 0;
        int t = 20;
        for (int i = 0; i < 24; i++)
        {
            double z = i % 2 == 0 ? 15 : 150; // ниже release-порога, затем снова выше порога
            var r = p.Process(Pen(1000 + i, 1000, z), t, s, TestScreen);
            if (r.Event == PenEventKind.Down) downs++;
            if (r.Event == PenEventKind.Up) ups++;
            if (r.Event == PenEventKind.Move) moves++;
            t += 8;
            Check(r.InContact, $"дребезг кадр {i}: контакт не потерян");
        }
        Check(downs == 0 && ups == 0 && moves > 0, "дребезг 24 кадра: ни одного лишнего Down/Up");

        // Настоящий подъём пера: после устойчивого нуля давления приходит ровно один Up.
        var release1 = p.Process(Pen(1050, 1000, 15), t, s, TestScreen);
        var release2 = p.Process(Pen(1051, 1000, 15), t + 30, s, TestScreen);
        Check(release1.InContact, "первый кадр настоящего подъёма ещё удерживается");
        Check(release2.Event == PenEventKind.Up && !release2.InContact, "устойчивый подъём завершает контакт одним Up");

        // Grace=0 — отпускание сразу.
        var zeroGrace = Fresh(); zeroGrace.Pressure.ReleaseGraceMs = 0;
        var pz = new PenPipeline();
        pz.Process(Pen(100, 100, 120), 0, zeroGrace, TestScreen);
        var immediate = pz.Process(Pen(101, 100, 10), 5, zeroGrace, TestScreen);
        Check(immediate.Event == PenEventKind.Up, "ReleaseGraceMs=0 отпускает сразу");

        // Hysteresis=0.
        var zeroHyst = Fresh(); zeroHyst.Pressure.ReleaseHysteresis = 0; zeroHyst.Pressure.ReleaseGraceMs = 0;
        var ph = new PenPipeline();
        ph.Process(Pen(100, 100, 120), 0, zeroHyst, TestScreen);
        var zBelow = ph.Process(Pen(101, 100, 50), 5, zeroHyst, TestScreen);
        Check(zBelow.InContact, "Z=50 при нулевом гистерезисе остаётся контактом");
        var zUnder = ph.Process(Pen(102, 100, 49), 10, zeroHyst, TestScreen);
        Check(zUnder.Event == PenEventKind.Up, "Z=49 при нулевом гистерезисе отпускает");

        // Таймаут тишины — это забота движка; проверим, что pipeline корректно сбрасывается.
        var pt = new PenPipeline();
        pt.Process(Pen(100, 100, 120), 0, s, TestScreen);
        var timeout = pt.ForceRelease();
        Check(timeout.Event == PenEventKind.Up && timeout.Pressure == 0, "ForceRelease по таймауту поднимает перо");
    }

    private static void TestTopAreaAndDuplicates()
    {
        var s = Fresh();
        var p = new PenPipeline();
        var hover = p.Process(Pen(2048, 2048, 30), 0, s, TestScreen);
        Check(hover.Event == PenEventKind.Hover, "обычное наведение перед верхней зоной");
        var topIdle = p.Process(Pen(610, 61210, 30), 10, s, TestScreen);
        Check(topIdle.Event == PenEventKind.Up && topIdle.InTopArea, "вход в верхнюю зону поднимает перо (даже из hover)");
        Check(topIdle.TopKeyIndex == 1 && !topIdle.TopKeyPressed, "в верхней зоне без давления клавиша не нажата");
        var topPress = p.Process(Pen(610, 61210, 300), 20, s, TestScreen);
        Check(topPress.TopKeyPressed && topPress.TopKeyIndex == 1 && topPress.Event == PenEventKind.None, "касание верхней клавиши: pressed, перо не рисует");
        var topHold = p.Process(Pen(610, 61210, 280), 30, s, TestScreen);
        Check(topHold.TopKeyPressed && topHold.Event == PenEventKind.None, "удержание верхней клавиши");
        var topDup = p.Process(Pen(610, 61210, 280), 40, s, TestScreen);
        Check(topDup.Duplicate && topDup.TopKeyPressed, "дубликат сохраняет pressed верхней клавиши");
        var topRelease = p.Process(Pen(610, 61210, 30), 50, s, TestScreen);
        Check(!topRelease.TopKeyPressed && topRelease.InTopArea, "подъём пера отпускает верхнюю клавишу");
        var back = p.Process(Pen(1000, 1000, 30), 60, s, TestScreen);
        Check(back.Event == PenEventKind.Hover && !back.InTopArea, "возврат из верхней зоны снова даёт Hover");

        // Верхняя панель выключена: зона всё равно не должна двигать курсор.
        var off = Fresh(); off.Output.TopKeysEnabled = false;
        var po = new PenPipeline();
        var topOff = po.Process(Pen(610, 62000, 800), 0, off, TestScreen);
        Check(topOff.InTopArea && !topOff.TopKeyPressed && topOff.Event == PenEventKind.None, "TopKeysEnabled=false: клавиша не нажимается, перо подавлено");

        // Пакет только с боковыми клавишами не должен двигать перо.
        var pb = new PenPipeline();
        pb.Process(Pen(3000, 3000, 800), 0, s, TestScreen);
        var lastGood = pb.Last;
        var onlyButtons = new RawReport(0, 0, 0, 2, 0xFF31, false);
        var afterButtonPacket = pb.Process(onlyButtons, 10, s, TestScreen);
        Check(afterButtonPacket.Event == PenEventKind.None && afterButtonPacket.IsPenReport == false, "пакет только с клавишами не генерирует событие пера");
        Check(afterButtonPacket.TabletButtons == 1 && afterButtonPacket.InContact, "пакет только с клавишами доносит маску E и не сбрасывает контакт");
        Check(afterButtonPacket.ScreenX == lastGood.ScreenX && afterButtonPacket.ScreenY == lastGood.ScreenY, "координаты пера не изменились от пакета клавиш");

        // Боковые кнопки пера.
        var buttons4 = pb.Process(Pen(3010, 3000, 800, 4), 20, s, TestScreen);
        var buttons6 = pb.Process(Pen(3020, 3000, 800, 6), 30, s, TestScreen);
        var buttonsNone = pb.Process(Pen(3030, 3000, 800, 2), 40, s, TestScreen);
        Check(buttons4.PenButtons == 1 && buttons6.PenButtons == 2 && buttonsNone.PenButtons == 0, "боковые кнопки пера декодируются 4→1, 6→2, 2→0");
    }

    private static void TestPenButtonStabilizer()
    {
        var st = new PenButtonStabilizer();
        Check(st.Filter(0, 0, 28) == 0, "исходно кнопки отпущены");
        Check(st.Filter(1, 10, 28) == 0, "первый сырой кадр нажатия ещё не применяется");
        Check(st.Filter(1, 38, 28) == 1, "после устойчивых 28 мс ближняя кнопка нажимается");
        Check(st.Filter(0, 50, 28) == 1, "одиночный кадр «отпущено» игнорируется");
        Check(st.Filter(1, 60, 28) == 1, "возврат сырого значения подтверждает удержание");
        Check(st.Filter(0, 70, 28) == 1, "начало настоящего отпускания ждёт окно");
        Check(st.Filter(0, 98, 28) == 0, "устойчивое отпускание срабатывает после окна");

        // Краткий перескок на «другую кнопку» не должен отпускать уже нажатую.
        st.Reset();
        st.Filter(1, 0, 28);
        Check(st.Filter(1, 28, 28) == 1, "кнопка 1 нажата");
        Check(st.Filter(2, 40, 28) == 1, "перескок на кнопку 2 в первом кадре не меняет состояние");
        Check(st.Filter(2, 60, 28) == 1, "через 20 мс перескок всё ещё считается шумом");
        Check(st.Filter(2, 80, 28) == 1, "через 40 мс (меньше 56) кнопка 1 всё ещё удерживается");
        Check(st.Filter(2, 96, 28) == 2, "устойчивый перескок 56 мс переключает на кнопку 2");
        Check(st.Filter(0, 100, 28) == 2, "одиночный ноль не отпускает кнопку 2");
        Check(st.Filter(2, 110, 28) == 2, "возврат к кнопке 2 сохраняет её");

        // Ноль задержки = прямое управление (для диагностики).
        var direct = new PenButtonStabilizer();
        Check(direct.Filter(1, 0, 0) == 1, "debounce=0 сразу нажимает");
        Check(direct.Filter(0, 0, 0) == 0, "debounce=0 сразу отпускает");
        Check(direct.Filter(2, 12, 0) == 2, "debounce=0 сразу переключает кнопку");
    }

    private static void TestSmoothingAndGamma()
    {
        var s = Fresh();
        s.Pressure.Gamma = 0.5;
        var p = new PenPipeline();
        p.Process(Pen(1000, 1000, 30), 0, s, TestScreen);
        double z = s.Pressure.ContactThreshold +
                   (s.Pressure.RawPressureMax - s.Pressure.PressureMinRaw - s.Pressure.ContactThreshold) * 0.25;
        var half = p.Process(Pen(1000, 1000, z), 10, s, TestScreen);
        Check(half.Pressure > 495 && half.Pressure < 528, $"гамма 0.5 делает 25 % хода ~50 % давления (есть {half.Pressure})");

        var sg = Fresh();
        sg.Pressure.SmoothingPercent = 80;
        var ps = new PenPipeline();
        ps.Process(Pen(1000, 1000, 30), 0, sg, TestScreen);
        var d = ps.Process(Pen(1000, 1000, 250), 10, sg, TestScreen); // заметное давление
        var m = ps.Process(Pen(1000, 1000, 350), 20, sg, TestScreen); // сильное давление
        Check(m.Pressure > d.Pressure && m.Pressure < 1024, "сглаживание давления не прыгает на цель мгновенно");
        int prev = m.Pressure;
        bool converged = false;
        for (int i = 0; i < 80; i++)
        {
            var next = ps.Process(Pen(1000 + i, 1000, i % 2 == 0 ? 1140 : 1141), 30 + i * 5, sg, TestScreen);
            if (next.Pressure > 1000) { converged = true; break; }
            Check(next.Pressure >= prev || next.Duplicate, $"сглаженное давление растёт на шаге {i}");
            prev = next.Pressure;
        }
        Check(converged, "сглаженное давление сходится к максимуму");

        var st = Fresh();
        st.Pressure.Stabilization = 60;
        var pf = new PenPipeline();
        pf.Process(Pen(1000, 1000, 30), 0, st, TestScreen);
        pf.Process(Pen(1000, 1000, 800), 10, st, TestScreen);
        var rawSmall = CoordinateMapper.Map(1012, 1000, st.Area, TestScreen);
        var small = pf.Process(Pen(1012, 1000, 800), 20, st, TestScreen);
        Check(small.ScreenX < rawSmall.X, "стабилизация сглаживает малое смещение (запаздывает за сырым X)");
        var big = pf.Process(Pen(1300, 1000, 800), 30, st, TestScreen);
        var rawBig = CoordinateMapper.Map(1300, 1000, st.Area, TestScreen);
        Check(big.ScreenX == rawBig.X, "при быстром большом смещении стабилизация отключается (нет лишней задержки)");
    }

    // ───────────────────────── действия и настройки ─────────────────────────

    private static void TestShortcuts()
    {
        Check(ShortcutParser.Parse("").Kind == ShortcutKind.None, "пустая строка = выключено");
        Check(ShortcutParser.Parse("none").Kind == ShortcutKind.None, "none = выключено");
        Check(ShortcutParser.Parse("mode:toggle").Kind == ShortcutKind.ModeToggle, "mode:toggle");
        Check(ShortcutParser.Parse("MODE:PEN").Kind == ShortcutKind.ModePen, "mode:pen без учёта регистра");
        Check(ShortcutParser.Parse("mouse:right").Kind == ShortcutKind.MouseRight, "mouse:right");
        Check(ShortcutParser.Parse("mouse:wheeldown").Kind == ShortcutKind.MouseWheelDown, "mouse:wheeldown");

        var ctrlZ = ShortcutParser.Parse("Ctrl+Z");
        Check(ctrlZ.Kind == ShortcutKind.Keys && ctrlZ.Keys.SequenceEqual(new[] { 0xA2, 0x5A }), "Ctrl+Z → [LCtrl, Z]");
        var altTab = ShortcutParser.Parse("alt+tab");
        Check(altTab.Keys.SequenceEqual(new[] { 0xA4, 0x09 }), "alt+tab → [Alt, Tab]");
        var undo = ShortcutParser.Parse("Shift+Ctrl+Z");
        Check(undo.Keys.SequenceEqual(new[] { 0xA0, 0xA2, 0x5A }), "модификаторы нормализуются первыми");
        var winD = ShortcutParser.Parse("Win+D");
        Check(winD.Keys.SequenceEqual(new[] { 0x5B, 0x44 }), "Win+D");
        var b1 = ShortcutParser.Parse("[");
        Check(b1.Kind == ShortcutKind.Keys && b1.Keys.SequenceEqual(new[] { 0xDB }), "одиночная [");
        var b2 = ShortcutParser.Parse("]");
        Check(b2.Keys.SequenceEqual(new[] { 0xDD }), "одиночная ]");
        var plus = ShortcutParser.Parse("Ctrl+Plus");
        Check(plus.Keys.SequenceEqual(new[] { 0xA2, 0xBB }), "Ctrl+Plus");
        var plus2 = ShortcutParser.Parse("Ctrl++");
        Check(plus2.Keys.SequenceEqual(new[] { 0xA2, 0xBB }), "Ctrl++ тоже распознаётся как Ctrl+Plus");
        var minus = ShortcutParser.Parse("Ctrl+Minus");
        Check(minus.Keys.SequenceEqual(new[] { 0xA2, 0xBD }), "Ctrl+Minus");
        var f13 = ShortcutParser.Parse("F13");
        Check(f13.Keys.SequenceEqual(new[] { 0x7C }), "F13");
        var holdCtrl = ShortcutParser.Parse("LeftCtrl");
        Check(holdCtrl.Keys.SequenceEqual(new[] { 0xA2 }), "LeftCtrl как удерживаемая клавиша");
        var vol = ShortcutParser.Parse("VolumeMute");
        Check(vol.Keys.SequenceEqual(new[] { 0xAD }), "VolumeMute");
        var calc = ShortcutParser.Parse("Calculator");
        Check(calc.Keys.SequenceEqual(new[] { 0xB7 }), "Calculator");
        Check(ShortcutParser.Parse("Foo+Bar").Kind == ShortcutKind.None, "неизвестное действие = None");
        Check(ShortcutParser.Parse("Ctrl+Nope").Kind == ShortcutKind.None, "неизвестная клавиша в комбинации = None");
        Check(ShortcutParser.Parse("F25").Kind == ShortcutKind.None, "F25 вне диапазона");
    }

    private static void TestSettings()
    {
        var s = AppSettings.CreateDefault();
        Check(s.TabletButtons.Count == 12 && s.TopKeys.Count == 10, "по умолчанию 12 клавиш планшета и 10 верхних");
        Check(s.Pressure.ContactThreshold == 50 && s.Pressure.RawPressureMax == 1700 && s.Pressure.PressureMinRaw == 1250,
            "дефолтная калибровка T501 2024: покой 1700, порог Z=50, полная шкала при сыром 1250");
        Check(s.Pressure.ContactRetentionRaw == 1400, "дефолтный порог удержания начатого касания по raw — 1400");
        Check(s.Pressure.PenButtonDebounceMs == 28, "дефолтный антидребезг боковых кнопок 28 мс");
        Check(s.Output.Mode == OutputMode.PenInk, "режим по умолчанию — Windows Ink");
        var clone = s.Clone();
        clone.Pressure.ContactThreshold = 600;
        clone.TabletButtons[0].Action = "F13";
        Check(s.Pressure.ContactThreshold == 50 && s.TabletButtons[0].Action == "E", "Clone независим от оригинала");

        string dir = Path.Combine(Path.GetTempPath(), "t605-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "settings.json");
        try
        {
            s.Area.Rotation = 180; s.Output.Mode = OutputMode.Mouse; s.Pressure.Gamma = 1.35; s.TopKeys[3].Action = "LaunchMail";
            SettingsStore.Save(file, s);
            var loaded = SettingsStore.Load(file, out string? warn);
            Check(warn == null && loaded.Area.Rotation == 180 && loaded.Output.Mode == OutputMode.Mouse && Math.Abs(loaded.Pressure.Gamma - 1.35) < 1e-9, "JSON сохраняет и восстанавливает настройки");
            Check(loaded.TopKeys[3].Action == "LaunchMail" && loaded.TabletButtons.Count == 12, "привязки кнопок сохраняются");
            File.WriteAllText(file, "{ это не json");
            var broken = SettingsStore.Load(file, out string? warn2);
            Check(warn2 != null && broken.TabletButtons.Count == 12 && broken.Pressure.ContactThreshold == 50, "повреждённый JSON не роняет драйвер — берутся значения по умолчанию");
            File.WriteAllText(file, "{\"Area\":{\"Left\":9000,\"Top\":-5,\"Right\":10,\"Bottom\":-100},\"Pressure\":{\"RawPressureMax\":100,\"ContactThreshold\":99999,\"Gamma\":-10,\"SmoothingPercent\":999},\"TabletButtons\":[],\"TopKeys\":[]}");
            var weird = SettingsStore.Load(file, out _);
            Check(weird.Area.Left >= 0 && weird.Area.Right > weird.Area.Left && weird.Area.Top >= 0 && weird.Area.Bottom > weird.Area.Top, "битые координаты области нормализуются");
            Check(weird.Pressure.RawPressureMax >= 1024 && weird.Pressure.ContactThreshold >= 0 && weird.Pressure.ContactThreshold <= 1800 && weird.Pressure.PressureMinRaw >= 0, "битые параметры давления нормализуются");
            Check(weird.Pressure.Gamma >= 0.3 && weird.Pressure.Gamma <= 3 && weird.Pressure.SmoothingPercent <= 90, "гамма и сглаживание в допустимых пределах");
            Check(weird.TabletButtons.Count == 12 && weird.TopKeys.Count == 10, "недостающие привязки восстанавливаются");

            // Миграция старого «горячего» профиля v1 (максимум 900): сильное нажатие
            // реально даёт сырое ~1250, поэтому шкала должна стать 1250.
            var old = SettingsStore.LoadFromText("{\"Version\":1,\"Pressure\":{\"RawPressureMax\":2048,\"ContactThreshold\":550,\"PressureMinRaw\":900}}");
            Check(old.Version == 3 && old.Pressure.PressureMinRaw == 1250 && old.Pressure.RawPressureMax == 1700 && old.Pressure.ContactThreshold == 50,
                "v1 с дефолтной калибровкой мигрирует 900 → 1250 и 2048/550 → 1700/50");
            var oldCustom = SettingsStore.LoadFromText("{\"Version\":1,\"Pressure\":{\"RawPressureMax\":3000,\"ContactThreshold\":550,\"PressureMinRaw\":900}}");
            Check(oldCustom.Version == 3 && oldCustom.Pressure.PressureMinRaw == 900 && oldCustom.Pressure.RawPressureMax == 3000 && oldCustom.Pressure.ContactThreshold == 550,
                "изменённую пользователем калибровку миграция не трогает");
            var oldLower = SettingsStore.LoadFromText("{\"Version\":1,\"Pressure\":{\"RawPressureMax\":2048,\"ContactThreshold\":550,\"PressureMinRaw\":1000}}");
            Check(oldLower.Pressure.PressureMinRaw == 1250 && oldLower.Pressure.RawPressureMax == 1700,
                "старый заниженный максимум 1000 тоже исправляется на 1250");
            var v2Defaults = SettingsStore.LoadFromText("{\"Version\":2,\"Pressure\":{\"RawPressureMax\":2048,\"ContactThreshold\":550,\"PressureMinRaw\":1250,\"Gamma\":1.35}}");
            Check(v2Defaults.Version == 3 && v2Defaults.Pressure.RawPressureMax == 1700 && v2Defaults.Pressure.ContactThreshold == 50 && Math.Abs(v2Defaults.Pressure.Gamma - 1.35) < 1e-9,
                "v2 с заводской калибровкой переходит на 1700/50, сохраняя гамму");
            var v2Tweaked = SettingsStore.LoadFromText("{\"Version\":2,\"Output\":{\"Mode\":\"Mouse\"},\"Pressure\":{\"RawPressureMax\":2048,\"ContactThreshold\":564,\"PressureMinRaw\":1280}}");
            Check(v2Tweaked.Version == 3 && v2Tweaked.Pressure.RawPressureMax == 1700 && v2Tweaked.Pressure.ContactThreshold == 50 && v2Tweaked.Pressure.PressureMinRaw == 1250,
                "v2 со старой базой 2048 и подстроенными 564/1280 переводится на новую шкалу 1700/50/1250");
            Check(v2Tweaked.Output.Mode == OutputMode.Mouse, "миграция давления не меняет выбранный пользователем режим вывода");
            var v2Custom = SettingsStore.LoadFromText("{\"Version\":2,\"Pressure\":{\"RawPressureMax\":1800,\"ContactThreshold\":400,\"PressureMinRaw\":1000}}");
            Check(v2Custom.Pressure.RawPressureMax == 1800 && v2Custom.Pressure.ContactThreshold == 400 && v2Custom.Pressure.PressureMinRaw == 1000,
                "v2 с ручной калибровкой сохраняет все три пользовательских значения");
            Check(AppSettings.CreateDefault().Version == 3, "новый профиль имеет версию 3");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestActionTable()
    {
        var s = AppSettings.CreateDefault();
        for (int i = 0; i < AppSettings.TabletButtonCount; i++)
        {
            var parsed = ShortcutParser.Parse(s.TabletButtons[i].Action);
            Check(parsed.Kind != ShortcutKind.None, $"дефолтное действие клавиши {i} ({s.TabletButtons[i].Name}) распознаётся: {s.TabletButtons[i].Action}");
        }
        for (int i = 0; i < AppSettings.TopKeyCount; i++)
        {
            var parsed = ShortcutParser.Parse(s.TopKeys[i].Action);
            Check(parsed.Kind == ShortcutKind.Keys, $"дефолтное действие верхней клавиши {i} ({s.TopKeys[i].Name}) распознаётся: {s.TopKeys[i].Action}");
        }
        Check(ShortcutParser.Parse(s.PenButton1Action).Kind == ShortcutKind.MouseRight && ShortcutParser.Parse(s.PenButton2Action).Kind == ShortcutKind.MouseMiddle, "боковые кнопки пера: ПКМ и СКМ по умолчанию");
        Check(s.TabletButtons[1].Action == "mode:toggle", "клавиша B переключает режим");
    }

    private static void TestRawCaptureFile()
    {
        string logDir = Path.Combine(Path.GetTempPath(), "t605-log-" + Guid.NewGuid().ToString("N"));
        string? path = null;
        try
        {
            using (var engine = new DriverEngine(new DriverLog(logDir, false), AppSettings.CreateDefault()))
            {
                path = engine.StartPenCapture();
                Check(path != null && engine.RawCaptureActive, "StartPenCapture создаёт файл и включает запись");
                Check(path != null && path.Contains("pen-capture-") && path.EndsWith(".csv"), "имя файла содержит pen-capture и .csv");
                string? stopped = engine.StopPenCapture();
                Check(stopped == path && File.Exists(stopped), "StopPenCapture сохраняет CSV");
                string text = File.ReadAllText(path!);
                Check(text.StartsWith("time_ms,valid,raw_x,raw_y,raw_pressure,raw_z,raw_status,out_pressure,in_contact,in_range,duplicate,raw_pen_button,raw_aux_keys,raw_hex"),
                    "CSV содержит все поля сырого пера и кнопок");
            }
            Check(path != null && File.Exists(path), "повторное сохранение при остановке движка не теряет файл");
        }
        finally
        {
            try { if (path != null) File.Delete(path); } catch { }
            try { Directory.Delete(logDir, true); } catch { }
        }
    }

    // ───────────────────────── живой HID ─────────────────────────

    /// <summary>
    /// Диагностическая запись HID без инъекции ввода: --record секунды путь.csv.
    /// В отличие от кнопки в окне пишет и короткие, и некорректные пакеты, ничего не фильтруя.
    /// </summary>
    private static int RecordRaw(string[] args, int index)
    {
        int seconds = 30;
        if (index + 1 < args.Length)
            int.TryParse(args[index + 1], out seconds);
        seconds = Math.Clamp(seconds, 1, 300);
        string path = index + 2 < args.Length
            ? Path.GetFullPath(args[index + 2])
            : Path.Combine(Path.GetTempPath(), "t605-raw-probe.csv");
        try
        {
            var all = HidDiscovery.EnumerateTarget();
            using var dev = HidTabletDevice.Open(all, line => Console.WriteLine(line));
            Console.WriteLine($"REC {dev.ProductName} -> {path} ({seconds} s)");
            using var writer = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine("time_ms,len,hex");
            var sw = Stopwatch.StartNew();
            int count = 0;
            while (sw.ElapsedMilliseconds < seconds * 1000L)
            {
                if (!dev.TryRead(20, out byte[] report))
                    continue;
                writer.WriteLine($"{sw.ElapsedMilliseconds},{report.Length},{Convert.ToHexString(report)}");
                count++;
            }
            Console.WriteLine($"REC_DONE packets={count} elapsed={sw.ElapsedMilliseconds}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("REC_ERROR " + ex);
            return 1;
        }
    }

    /// <summary>Прогон CSV от --record через текущий PenPipeline: --replay путь.csv.</summary>
    private static int ReplayRaw(string[] args, int index)
    {
        if (index + 1 >= args.Length)
        {
            Console.WriteLine("REPLAY_ERROR укажите путь к CSV");
            return 2;
        }
        try
        {
            var settings = AppSettings.CreateDefault();
            var pipeline = new PenPipeline();
            int total = 0, downs = 0, ups = 0, moves = 0, hovers = 0, airDowns = 0;
            int heldThroughStatus = 0, badReleases = 0, maxPressure = 0;
            var statusCounts = new SortedDictionary<int, int>();
            var touchMisses = 0;
            foreach (string line in File.ReadLines(args[index + 1]).Skip(1))
            {
                string[] parts = line.Split(',');
                if (parts.Length < 3 || !long.TryParse(parts[0], out long t) || !int.TryParse(parts[1], out int len))
                    continue;
                byte[] bytes = Convert.FromHexString(parts[2].Trim());
                if (bytes.Length < Math.Min(len, 13) || !T501Protocol.TryParse(bytes, out var raw))
                    continue;
                var p = pipeline.Process(raw, t, settings, TestScreen);
                total++;
                statusCounts[raw.Status] = statusCounts.GetValueOrDefault(raw.Status) + 1;
                if (p.Event == PenEventKind.Down)
                {
                    downs++;
                    if (raw.Status != T501Protocol.StatusTouch) airDowns++;
                }
                else if (p.Event == PenEventKind.Up) ups++;
                else if (p.Event == PenEventKind.Move) moves++;
                else if (p.Event == PenEventKind.Hover) hovers++;
                if (raw.Status == T501Protocol.StatusTouch && p.Event == PenEventKind.Move && !p.InContact)
                    touchMisses++;
                if (p.Event == PenEventKind.Move && p.InContact && raw.Status != T501Protocol.StatusTouch)
                    heldThroughStatus++;
                if (p.Event == PenEventKind.Move && p.InContact)
                    maxPressure = Math.Max(maxPressure, p.Pressure);
                if (p.Event == PenEventKind.Up &&
                    (raw.Status == T501Protocol.StatusTouch || raw.RawPressure <= settings.Pressure.ContactRetentionRaw))
                    badReleases++;
                if (p.Event is PenEventKind.Down or PenEventKind.Up)
                    Console.WriteLine($"  t={t,7} {p.Event,-5} raw=({raw.X},{raw.Y}) rawP={raw.RawPressure} status=0x{raw.Status:x2} outP={p.Pressure,4} screen=({p.ScreenX},{p.ScreenY})");
            }
            Console.WriteLine($"REPLAY packets={total} Down={downs} Move={moves} Hover={hovers} Up={ups} airDowns={airDowns} touchMovesWithoutContact={touchMisses} heldThroughStatus={heldThroughStatus} maxPressure={maxPressure} badReleases={badReleases}");
            Console.WriteLine("REPLAY statuses: " + string.Join(", ", statusCounts.Select(kv => $"0x{kv.Key:x2}={kv.Value}")));
            return airDowns == 0 && touchMisses == 0 && badReleases == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("REPLAY_ERROR " + ex.Message);
            return 1;
        }
    }

    private static void TestLiveHid()
    {
        IReadOnlyList<HidInterfaceInfo> all;
        try { all = HidDiscovery.EnumerateTarget(); }
        catch (Exception ex) { Fail("HidDiscovery: " + ex.Message); return; }
        Check(all.Count >= 2, $"найдены HID-коллекции T501 (найдено {all.Count})");
        if (all.Count < 2)
            return;
        var (data, control) = HidDiscovery.SelectCollections(all);
        Check(data.InputReportLength == 64 && data.UsagePage == 0xFFA0, "выбрана 64-байтная вендорская коллекция пера");
        Check(control.InputReportLength == 8 && control.FeatureReportLength == 8, "выбрана 8-байтная управляющая коллекция");
        Check(data.Product.Contains("T501") || data.Product.Contains("T605"), $"product string: {data.Product}");
        try
        {
            using var dev = HidTabletDevice.Open(all, line => Console.WriteLine("        " + line));
            Console.WriteLine($"        открыто: {dev.ProductName}");
            var sw = Stopwatch.StartNew();
            int reports = 0, parsed = 0, timeouts = 0;
            while (sw.ElapsedMilliseconds < 1500)
            {
                if (dev.TryRead(35, out byte[] report))
                {
                    reports++;
                    if (T501Protocol.TryParse(report, out _)) parsed++;
                }
                else timeouts++;
            }
            Check(true, $"overlapped-чтение 1.5 с без исключений (отчётов: {reports}, таймаутов: {timeouts}, разобрано: {parsed})");
            Check(timeouts > 0, "штатные таймауты в покое не считаются разрывом связи");
        }
        catch (Exception ex)
        {
            Fail("живое HID-чтение: " + ex.Message);
        }
    }

    // ───────────────────────── живой ввод пера ─────────────────────────

    private const int WM_POINTERUPDATE = 0x0245;
    private const int WM_POINTERDOWN = 0x0246;
    private const int WM_POINTERUP = 0x0247;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public uint pointerType, pointerId, frameId, pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public POINT ptPixelLocation, ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw;
        public uint dwTime, historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_PEN_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint penFlags, penMask, pressure, rotation;
        public int tiltX, tiltY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetPointerPenInfo(uint pointerId, out POINTER_PEN_INFO penInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterPointerInputTarget(IntPtr hwnd, uint pointerType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPointerInputTarget(IntPtr hwnd, uint pointerType);

    private sealed class PenProbeForm : System.Windows.Forms.Form
    {
        public readonly object Gate = new();
        public readonly ManualResetEventSlim Ready = new(false);
        public int PointerMessages { get; private set; }
        public int MaxPressure { get; private set; }
        public int DownMessages { get; private set; }
        public int UpMessages { get; private set; }
        public int MouseMoveMessages { get; private set; }
        public int LeftDownMessages { get; private set; }
        public int LeftUpMessages { get; private set; }
        public int RegisterResult { get; private set; }
        public bool ContactFlagSeen { get; private set; }
        public Point CenterScreen { get; private set; }
        public int PressuresSeen { get; private set; }
        private readonly HashSet<int> _pressures = new();

        public PenProbeForm()
        {
            Text = "T605 Studio · проверка ввода пера";
            Width = 620;
            Height = 400;
            StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            var area = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            TopMost = true;
            ShowInTaskbar = true;
            BackColor = Color.FromArgb(15, 22, 35);
            ForeColor = Color.FromArgb(242, 245, 252);
            Font = new Font("Segoe UI", 12);
            DoubleBuffered = true;
            Shown += (_, _) =>
            {
                CenterScreen = PointToScreen(new Point(Width / 2, Height / 2));
                Activate();
                Focus();
                Ready.Set();
            };
            FormClosed += (_, _) => Ready.Set();
        }

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            System.Windows.Forms.TextRenderer.DrawText(e.Graphics, "Проверка синтетического пера Windows Ink…\r\nОкно закроется автоматически.",
                Font, ClientRectangle, ForeColor,
                System.Windows.Forms.TextFormatFlags.HorizontalCenter | System.Windows.Forms.TextFormatFlags.VerticalCenter | System.Windows.Forms.TextFormatFlags.WordBreak);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterResult = RegisterPointerInputTarget(Handle, 3) ? 1 : -Marshal.GetLastWin32Error();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { UnregisterPointerInputTarget(Handle, 3); } catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x0200) MouseMoveMessages++;
            if (m.Msg == 0x0201) LeftDownMessages++;
            if (m.Msg == 0x0202) LeftUpMessages++;
            if (m.Msg is >= WM_POINTERUPDATE and <= WM_POINTERUP || m.Msg == WM_POINTERUPDATE)
            {
                int id = (int)(m.WParam.ToInt64() & 0xFFFF);
                if (GetPointerPenInfo((uint)id, out var info))
                {
                    lock (Gate)
                    {
                        PointerMessages++;
                        int pressure = (int)info.pressure;
                        if (pressure > MaxPressure) MaxPressure = pressure;
                        if (pressure > 0) _pressures.Add(pressure);
                        PressuresSeen = _pressures.Count;
                        if ((info.pointerInfo.pointerFlags & 0x4) != 0 || info.penMask != 0) ContactFlagSeen = true;
                        if (m.Msg == WM_POINTERDOWN) DownMessages++;
                        if (m.Msg == WM_POINTERUP) UpMessages++;
                    }
                }
            }
            base.WndProc(ref m);
        }
    }

    private static void TestInputInjection()
    {
        Console.WriteLine();
        Console.WriteLine("── Синтетическое перо Windows Ink (PT_PEN) ──");
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        System.Windows.Forms.Application.EnableVisualStyles();
        Point originalCursor = System.Windows.Forms.Cursor.Position;
        var form = new PenProbeForm();
        var thread = new Thread(() =>
        {
            try
            {
                form.Ready.Wait(5000);
                Point c = form.CenterScreen;
                Thread.Sleep(400);
                Console.WriteLine($"        form bounds={form.Bounds}, centerScreen={c}, cursor before={System.Windows.Forms.Cursor.Position}");
                using var injector = new InputInjector(OutputMode.PenInk);
                injector.InjectPen(new ProcessedPointer { Event = PenEventKind.Hover, ScreenX = c.X - 80, ScreenY = c.Y, InContact = false });
                Thread.Sleep(40);
                Console.WriteLine($"        cursor after hover={System.Windows.Forms.Cursor.Position}");
                injector.InjectPen(new ProcessedPointer { Event = PenEventKind.Down, ScreenX = c.X - 80, ScreenY = c.Y, Pressure = 200, InContact = true });
                Thread.Sleep(40);
                Console.WriteLine($"        cursor after down={System.Windows.Forms.Cursor.Position}");
                for (int i = 1; i <= 24; i++)
                {
                    int x = c.X - 80 + i * 7;
                    int pressure = 200 + (int)Math.Round(824 * i / 24.0);
                    injector.InjectPen(new ProcessedPointer { Event = PenEventKind.Move, ScreenX = x, ScreenY = c.Y + (int)(18 * Math.Sin(i * Math.PI / 12)), Pressure = pressure, InContact = true });
                    Thread.Sleep(12);
                }
                Thread.Sleep(30);
                injector.InjectPen(new ProcessedPointer { Event = PenEventKind.Up, ScreenX = c.X + 88, ScreenY = c.Y, Pressure = 0, InContact = false });
                Thread.Sleep(250);
            }
            catch (Exception ex)
            {
                Console.WriteLine("        injection exception: " + ex);
                Fail("исключение при инъекции PT_PEN: " + ex.Message);
            }
            finally
            {
                try { form.BeginInvoke(new Action(() => form.Close())); } catch { }
            }
        }) { IsBackground = true };
        thread.Start();
        var guard = new System.Windows.Forms.Timer { Interval = 8000 };
        guard.Tick += (_, _) => { guard.Stop(); form.Close(); };
        guard.Start();
        System.Windows.Forms.Application.Run(form);
        guard.Stop();
        thread.Join(1000);
        System.Windows.Forms.Cursor.Position = originalCursor;

        lock (form.Gate)
        {
            Console.WriteLine($"        register={form.RegisterResult}; WM_POINTER: {form.PointerMessages}, WM_POINTERDOWN: {form.DownMessages}, WM_POINTERUP: {form.UpMessages}, max pressure: {form.MaxPressure}, unique nonzero: {form.PressuresSeen}; mouse move/down/up: {form.MouseMoveMessages}/{form.LeftDownMessages}/{form.LeftUpMessages}");
            Check(form.PointerMessages > 0, "окно получило хотя бы одно сообщение WM_POINTER от синтетического пера");
            Check(form.DownMessages >= 1, "получено WM_POINTERDOWN");
            Check(form.UpMessages >= 1, "получено WM_POINTERUP");
            Check(form.MaxPressure >= 900, $"до окна дошло высокое давление (максимум {form.MaxPressure} из 1024)");
            Check(form.PressuresSeen >= 8, $"давление меняется по ходу штриха (уникальных значений: {form.PressuresSeen})");
        }
    }
}
