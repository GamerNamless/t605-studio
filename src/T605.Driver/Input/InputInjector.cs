using System.ComponentModel;
using System.Runtime.InteropServices;
using T605.Core;
using T605.Driver.Native;
using static T605.Driver.Native.InputNative;

namespace T605.Driver.Input;

/// <summary>
/// Единая точка вывода: синтетическое перо Windows Ink (PT_PEN, давление 0..1024),
/// абсолютная мышь для режима совместимости, мышиные кнопки/колесо и клавиатура.
/// Все методы должны вызываться из одного потока драйвера.
/// </summary>
public sealed class InputInjector : IDisposable
{
    private IntPtr _penDevice;
    private bool _penInRange;
    private bool _penInContact;
    private int _lastPenX;
    private int _lastPenY;

    public OutputMode Mode { get; private set; }
    public bool PenInContact => _penInContact;

    public InputInjector(OutputMode mode)
    {
        SetMode(mode);
    }

    public void SetMode(OutputMode mode)
    {
        if (Mode == mode && (mode == OutputMode.Mouse || _penDevice != IntPtr.Zero))
            return;
        ReleasePen();
        _penInRange = false;
        _penInContact = false;
        Mode = mode;
        // Синтетический PT_PEN-девайс живёт до выхода из программы. Windows
        // не любит быстрое пересоздание Digitizer-устройств, поэтому при
        // переключении «перо → мышь → перо» мы переиспользуем тот же handle.
        if (mode == OutputMode.PenInk && _penDevice == IntPtr.Zero)
            CreatePen();
    }

    private void CreatePen()
    {
        _penDevice = CreateSyntheticPointerDevice(PT_PEN, 1, POINTER_FEEDBACK_DEFAULT);
        if (_penDevice == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, "Windows не разрешила создать синтетическое перо (PT_PEN).");
        }
        _penInRange = false;
        _penInContact = false;
    }

    private void DestroyPen()
    {
        if (_penDevice != IntPtr.Zero)
        {
            DestroySyntheticPointerDevice(_penDevice);
            _penDevice = IntPtr.Zero;
        }
        _penInRange = false;
        _penInContact = false;
    }

    /// <summary>Подаёт событие пера в Windows Ink. Возвращает false в режиме мыши.</summary>
    public bool InjectPen(ProcessedPointer p)
    {
        if (Mode != OutputMode.PenInk || _penDevice == IntPtr.Zero)
            return false;

        switch (p.Event)
        {
            case PenEventKind.Hover:
                SendPenHover(p.ScreenX, p.ScreenY);
                return true;
            case PenEventKind.Down:
                SendPenDown(p.ScreenX, p.ScreenY, p.Pressure);
                return true;
            case PenEventKind.Move:
                if (p.InContact)
                    SendPenMove(p.ScreenX, p.ScreenY, p.Pressure);
                else
                    SendPenHover(p.ScreenX, p.ScreenY);
                return true;
            case PenEventKind.Up:
                SendPenUp(p.ScreenX, p.ScreenY);
                return true;
            default:
                return true;
        }
    }

    private void SendPenHover(int x, int y)
    {
        uint flags = _penInRange && !_penInContact
            ? POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE
            : POINTER_FLAG_INRANGE;
        SendPen(flags, x, y, 0);
        _penInRange = true;
        _penInContact = false;
        _lastPenX = x;
        _lastPenY = y;
    }

    private void SendPenDown(int x, int y, int pressure)
    {
        // DOWN обязателен для перехода в контакт. Если перед этим было наведение,
        // Windows всё равно ожидает явный DOWN, иначе приложение может не начать штрих.
        uint flags = POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
        SendPen(flags, x, y, pressure);
        _penInRange = true;
        _penInContact = true;
        _lastPenX = x;
        _lastPenY = y;
    }

    private void SendPenMove(int x, int y, int pressure)
    {
        if (!_penInRange || !_penInContact)
        {
            SendPenDown(x, y, pressure);
            return;
        }
        uint flags = POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
        SendPen(flags, x, y, pressure);
        _lastPenX = x;
        _lastPenY = y;
    }

    private void SendPenUp(int x, int y)
    {
        if (!_penInRange && !_penInContact)
            return;
        SendPen(POINTER_FLAG_UP, x, y, 0);
        _penInRange = false;
        _penInContact = false;
        _lastPenX = x;
        _lastPenY = y;
    }

    public void ReleasePen()
    {
        if (_penInRange || _penInContact)
        {
            try { SendPenUp(_lastPenX, _lastPenY); }
            catch { /* остановка не должна падать из-за уже исчезнувшего устройства */ }
        }
        _penInRange = false;
        _penInContact = false;
    }

    private void SendPen(uint flags, int x, int y, int pressure)
    {
        if (_penDevice == IntPtr.Zero)
            return;
        var info = new POINTER_TYPE_INFO
        {
            type = PT_PEN,
            penInfo = new POINTER_PEN_INFO
            {
                pointerInfo = new POINTER_INFO
                {
                    pointerType = PT_PEN,
                    pointerId = 0,
                    pointerFlags = flags,
                    ptPixelLocation = new POINT { X = x, Y = y }
                },
                penFlags = 0,
                penMask = PEN_MASK_PRESSURE,
                pressure = (uint)Math.Clamp(pressure, 0, 1024)
            }
        };
        if (!InjectSyntheticPointerInput(_penDevice, ref info, 1))
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, "InjectSyntheticPointerInput(PT_PEN) завершился с ошибкой.");
        }
    }

    // ───────────────────────────── мышь ─────────────────────────────

    public void SendMouseMoveAbsolute(int screenX, int screenY)
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        int nx = (int)Math.Round((screenX - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ny = (int)Math.Round((screenY - vy) * 65535.0 / Math.Max(1, vh - 1));
        SendMouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, nx, ny, 0);
    }

    public void SendMouseButton(bool left, bool right, bool middle, bool down)
    {
        uint flags = 0;
        if (left) flags |= down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
        if (right) flags |= down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
        if (middle) flags |= down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
        if (flags != 0)
            SendMouse(flags, 0, 0, 0);
    }

    public void SendMouseWheel(int delta)
    {
        SendMouse(MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)delta));
    }

    private void SendMouse(uint flags, int dx, int dy, uint mouseData)
    {
        var inputs = new[]
        {
            new INPUT
            {
                type = INPUT_MOUSE,
                U = new INPUTUNION
                {
                    mi = new MOUSEINPUT
                    {
                        dx = dx,
                        dy = dy,
                        mouseData = mouseData,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            }
        };
        Send(inputs);
    }

    // ──────────────────────────── клавиатура ────────────────────────────

    public void SendKey(int virtualKey, bool down)
    {
        bool extended = virtualKey is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
            or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0xA3 or 0xA5;
        uint flags = (down ? 0u : KEYEVENTF_KEYUP) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u);
        var inputs = new[]
        {
            new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new INPUTUNION
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = (ushort)virtualKey,
                        wScan = 0,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            }
        };
        Send(inputs);
    }

    private static void Send(INPUT[] inputs)
    {
        int size = Marshal.SizeOf<INPUT>();
        uint sent = SendInput((uint)inputs.Length, inputs, size);
        if (sent != inputs.Length)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"SendInput отправил {sent} из {inputs.Length} событий (Win32 {err}). " +
                                          "Возможно, целевое приложение запущено с более высокими правами.");
        }
    }

    public void Dispose()
    {
        ReleasePen();
        DestroyPen();
    }
}
