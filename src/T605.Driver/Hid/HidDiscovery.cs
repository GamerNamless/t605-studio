using System.Runtime.InteropServices;
using T605.Core;
using T605.Driver.Native;

namespace T605.Driver.Hid;

/// <summary>Находит HID-коллекции планшета 08F2:6811 через SetupAPI.</summary>
public static class HidDiscovery
{
    public static IReadOnlyList<HidInterfaceInfo> EnumerateTarget()
    {
        var result = new List<HidInterfaceInfo>();
        HidNative.HidD_GetHidGuid(out Guid guid);
        IntPtr set = HidNative.SetupDiGetClassDevsW(
            ref guid, IntPtr.Zero, IntPtr.Zero,
            HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);
        if (set == HidNative.InvalidHandleValue || set == IntPtr.Zero)
            throw new HidDiscoveryException("SetupDiGetClassDevsW не вернул набор HID-устройств.");

        try
        {
            for (uint index = 0; ; index++)
            {
                var did = new HidNative.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>()
                };
                if (!HidNative.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref did))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 259) // ERROR_NO_MORE_ITEMS
                        break;
                    throw new HidDiscoveryException($"SetupDiEnumDeviceInterfaces: ошибка {err}.");
                }

                HidNative.SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out uint needed, IntPtr.Zero);
                if (needed == 0)
                    continue;
                IntPtr detail = Marshal.AllocHGlobal((int)needed);
                try
                {
                    // Для SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize = 8 на x64 и 6 на x86.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!HidNative.SetupDiGetDeviceInterfaceDetailW(set, ref did, detail, needed, out _, IntPtr.Zero))
                        continue;
                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4)) ?? "";
                    var info = Inspect(path);
                    if (info != null && info.VendorId == T501Protocol.VendorId && info.ProductId == T501Protocol.ProductId)
                        result.Add(info);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            HidNative.SetupDiDestroyDeviceInfoList(set);
        }
        return result;
    }

    private static HidInterfaceInfo? Inspect(string path)
    {
        IntPtr h = HidNative.CreateFileW(
            path, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == HidNative.InvalidHandleValue || h == IntPtr.Zero)
            return null;
        try
        {
            var attr = new HidNative.HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
            if (!HidNative.HidD_GetAttributes(h, ref attr))
                return null;
            if (attr.VendorID != T501Protocol.VendorId || attr.ProductID != T501Protocol.ProductId)
                return null;

            if (!HidNative.HidD_GetPreparsedData(h, out IntPtr pp))
                return null;
            HidNative.HIDP_CAPS caps;
            try
            {
                if (HidNative.HidP_GetCaps(pp, out caps) < 0)
                    return null;
            }
            finally
            {
                HidNative.HidD_FreePreparsedData(pp);
            }

            return new HidInterfaceInfo
            {
                Path = path,
                VendorId = attr.VendorID,
                ProductId = attr.ProductID,
                VersionNumber = attr.VersionNumber,
                UsagePage = caps.UsagePage,
                Usage = caps.Usage,
                InputReportLength = caps.InputReportByteLength,
                OutputReportLength = caps.OutputReportByteLength,
                FeatureReportLength = caps.FeatureReportByteLength,
                Product = ReadString(h, HidNative.HidD_GetProductString),
                Manufacturer = ""
            };
        }
        finally
        {
            HidNative.CloseHandle(h);
        }
    }

    private static string ReadString(IntPtr handle, Func<IntPtr, IntPtr, uint, bool> fn)
    {
        IntPtr buffer = Marshal.AllocHGlobal(1024);
        try
        {
            for (int i = 0; i < 1024; i++) Marshal.WriteByte(buffer, i, 0);
            if (!fn(handle, buffer, 1024))
                return "";
            return (Marshal.PtrToStringUni(buffer) ?? "").TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static (HidInterfaceInfo Data, HidInterfaceInfo Control) SelectCollections(IReadOnlyList<HidInterfaceInfo> all)
    {
        var data = all.FirstOrDefault(x =>
            x.UsagePage == 0xFFA0 && x.Usage == 1 && x.InputReportLength == T501Protocol.FullReportLength);
        var control = all.FirstOrDefault(x =>
            x.UsagePage == 0xFFA0 && x.Usage == 1 && x.InputReportLength == 8 && x.FeatureReportLength == 8);
        if (data == null || control == null)
            throw new HidDiscoveryException(
                "Найдено устройство 08F2:6811, но не найдены обе вендорские HID-коллекции T501 (64-байтный поток и 8-байтное управление).");
        return (data, control);
    }
}
