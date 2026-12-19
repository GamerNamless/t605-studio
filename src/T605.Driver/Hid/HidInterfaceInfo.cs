namespace T605.Driver.Hid;

public sealed class HidInterfaceInfo
{
    public string Path { get; init; } = "";
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public ushort VersionNumber { get; init; }
    public ushort UsagePage { get; init; }
    public ushort Usage { get; init; }
    public int InputReportLength { get; init; }
    public int OutputReportLength { get; init; }
    public int FeatureReportLength { get; init; }
    public string Product { get; init; } = "";
    public string Manufacturer { get; init; } = "";
}

public sealed class HidDiscoveryException : Exception
{
    public HidDiscoveryException(string message, Exception? inner = null) : base(message, inner) { }
}
