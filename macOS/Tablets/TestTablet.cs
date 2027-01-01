namespace MonitorSwitch.Mac;

/// <summary>
/// For tests in a debug build. MONITORSWITCH_TEST_TABLET (host:port) is the only tablet then, see tests/FakeTablet; "none" for no tablet.
/// MONITORSWITCH_TEST_PICTURE=1 sends a drawn picture, without a virtual screen and without recording one.
/// </summary>
internal static class TestTablet
{
#if DEBUG
    public static bool DrawnPicture => Environment.GetEnvironmentVariable("MONITORSWITCH_TEST_PICTURE") == "1";
    public static bool IsSet => Environment.GetEnvironmentVariable("MONITORSWITCH_TEST_TABLET") is { Length: > 0 };
    public static IReadOnlyList<Tablet> Listed { get; } = Read();
    private static IReadOnlyList<Tablet> Read()
    {
        string[] parts = (Environment.GetEnvironmentVariable("MONITORSWITCH_TEST_TABLET") ?? "").Split(':');
        return parts.Length == 2 && int.TryParse(parts[1], out int port) ? [new Tablet("test-tablet", "Test iPad", parts[0], port)] : [];
    }
#else
    public static bool DrawnPicture => false;
    public static bool IsSet => false;
    public static IReadOnlyList<Tablet> Listed => [];
#endif
}
