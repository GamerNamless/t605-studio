using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using T605.Core;
using T605.Driver.Native;

namespace T605.Driver.Hid;

public sealed class HidReadException : IOException
{
    public int NativeError { get; }
    public HidReadException(string message, int nativeError) : base(message)
    {
        NativeError = nativeError;
    }
}

/// <summary>
/// Одно открытое HID-соединение. Инициализирует полноэкранный режим, затем
/// читает 64-байтные отчёты через overlapped ReadFile с короткими ожиданиями.
/// Таймаут чтения — штатная ситуация (перо в воздухе), а не разрыв соединения.
/// </summary>
public sealed class HidTabletDevice : IDisposable
{
    private const uint WAIT_OBJECT_0 = 0;
    private const uint WAIT_TIMEOUT = 258;
    private const int ERROR_IO_PENDING = 997;
    private const int ERROR_OPERATION_ABORTED = 995;

    private IntPtr _handle;
    private IntPtr _readEvent;
    private IntPtr _buffer;
    private IntPtr _overlapped;
    private bool _pending;
    private bool _disposed;
    private readonly int _reportLength;

    public HidInterfaceInfo DataInterface { get; }
    public string ProductName { get; }

    private HidTabletDevice(HidInterfaceInfo data, IntPtr handle, int reportLength)
    {
        DataInterface = data;
        _handle = handle;
        _reportLength = reportLength;
        ProductName = string.IsNullOrWhiteSpace(data.Product) ? "T501 2024 [08F2:6811]" : data.Product;
        _readEvent = HidNative.CreateEventW(IntPtr.Zero, false, false, null);
        _buffer = Marshal.AllocHGlobal(reportLength);
        _overlapped = Marshal.AllocHGlobal(64);
        if (_readEvent == IntPtr.Zero || _buffer == IntPtr.Zero || _overlapped == IntPtr.Zero)
        {
            Dispose();
            throw new Win32Exception("Не удалось выделить ресурсы для overlapped-чтения HID.");
        }
    }

    public static HidTabletDevice Open(
        IReadOnlyList<HidInterfaceInfo> interfaces,
        Action<string>? log = null,
        bool fullHandshake = true)
    {
        var (data, control) = HidDiscovery.SelectCollections(interfaces);
        SendFullModeHandshake(control, log, fullHandshake);

        IntPtr handle = HidNative.CreateFileW(
            data.Path,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING,
            HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle == HidNative.InvalidHandleValue || handle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось открыть 64-байтную HID-коллекцию планшета.");

        return new HidTabletDevice(data, handle, T501Protocol.FullReportLength);
    }

    private static void SendFullModeHandshake(HidInterfaceInfo control, Action<string>? log, bool fullHandshake)
    {
        IntPtr h = HidNative.CreateFileW(
            control.Path,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == HidNative.InvalidHandleValue || h == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось открыть управляющую коллекцию планшета.");
        try
        {
            // Расширенная последовательность нужна T501 2024. Второй и четвёртый
            // отчёты совместимы со старыми T501/T605, поэтому она безопасна для обеих ревизий.
            byte[][] reports = fullHandshake
                ? T501Protocol.FullModeReports
                : [T501Protocol.FullModeReports[1]];
            foreach (var report in reports)
            {
                byte[] copy = report.ToArray();
                if (!HidNative.HidD_SetFeature(h, copy, (uint)copy.Length))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, $"Планшет отклонил команду перехода в полноэкранный режим (HidD_SetFeature, ошибка {err}).");
                }
                Thread.Sleep(fullHandshake ? 12 : 2);
            }
            log?.Invoke("Полноэкранный режим T501 подтверждён управляющей коллекцией.");
        }
        finally
        {
            HidNative.CloseHandle(h);
        }
    }

    /// <summary>
    /// Ждёт один отчёт не дольше timeoutMs. false без исключения означает штатный таймаут.
    /// </summary>
    public bool TryRead(int timeoutMs, out byte[] report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        report = [];
        if (!_pending)
        {
            HidNative.ResetEvent(_readEvent);
            ZeroOverlapped();
            Marshal.WriteIntPtr(_overlapped, IntPtr.Size == 8 ? 24 : 16, _readEvent);
            bool ok = HidNative.ReadFile(_handle, _buffer, (uint)_reportLength, out uint bytesRead, _overlapped);
            if (ok)
            {
                if (bytesRead > 0)
                {
                    report = ReadBuffer((int)Math.Min(bytesRead, (uint)_reportLength));
                    return true;
                }
                return false;
            }
            int err = Marshal.GetLastWin32Error();
            if (err != ERROR_IO_PENDING)
                throw MakeReadError(err);
            _pending = true;
        }

        uint wait = HidNative.WaitForSingleObject(_readEvent, (uint)Math.Max(1, timeoutMs));
        if (wait == WAIT_TIMEOUT)
            return false;
        if (wait != WAIT_OBJECT_0)
        {
            int err = Marshal.GetLastWin32Error();
            _pending = false;
            throw MakeReadError(err == 0 ? 31 : err);
        }

        if (!HidNative.GetOverlappedResult(_handle, _overlapped, out uint transferred, false))
        {
            int err = Marshal.GetLastWin32Error();
            _pending = false;
            if (err == ERROR_OPERATION_ABORTED)
                return false;
            throw MakeReadError(err);
        }
        _pending = false;
        if (transferred > 0)
        {
            report = ReadBuffer((int)Math.Min(transferred, (uint)_reportLength));
            return true;
        }
        return false;
    }

    private byte[] ReadBuffer(int count)
    {
        var data = new byte[count];
        Marshal.Copy(_buffer, data, 0, count);
        return data;
    }

    private void ZeroOverlapped()
    {
        for (int offset = 0; offset < 32; offset += 8)
            Marshal.WriteInt64(_overlapped, offset, 0);
    }

    private static HidReadException MakeReadError(int nativeError)
    {
        string text = nativeError switch
        {
            1167 => "планшет отключён (ERROR_DEVICE_NOT_CONNECTED)",
            1617 => "устройство было удалено (ERROR_DEVICE_REMOVED)",
            31 => "сбой HID-канала (ERROR_GEN_FAILURE)",
            5 => "доступ к HID-коллекции запрещён (ERROR_ACCESS_DENIED)",
            6 => "недействительный дескриптор HID",
            109 => "канал HID закрыт (ERROR_BROKEN_PIPE)",
            _ => "ошибка чтения HID"
        };
        return new HidReadException($"Планшет: {text}, код Win32 {nativeError}.", nativeError);
    }

    private void CancelPending()
    {
        if (!_pending || _handle == IntPtr.Zero)
            return;
        try
        {
            HidNative.CancelIoEx(_handle, _overlapped);
            HidNative.GetOverlappedResult(_handle, _overlapped, out _, true);
        }
        catch
        {
            // Закрытие соединения не должно выбрасывать вторичное исключение.
        }
        _pending = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { CancelPending(); } catch { }
        if (_handle != IntPtr.Zero && _handle != HidNative.InvalidHandleValue)
            HidNative.CloseHandle(_handle);
        if (_readEvent != IntPtr.Zero)
            HidNative.CloseHandle(_readEvent);
        if (_buffer != IntPtr.Zero)
            Marshal.FreeHGlobal(_buffer);
        if (_overlapped != IntPtr.Zero)
            Marshal.FreeHGlobal(_overlapped);
        _handle = _readEvent = _buffer = _overlapped = IntPtr.Zero;
    }
}
