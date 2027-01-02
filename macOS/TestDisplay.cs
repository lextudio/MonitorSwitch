using System.IO;
using System.Text.Json;

namespace MonitorSwitch.Mac;

/// <summary>
/// A display that is only a file, so several copies of a debug build on one computer can play several computers that share a
/// display. MONITORSWITCH_TEST is the file; MONITORSWITCH_TEST_OWN the input of this copy, none when it is not connected;
/// MONITORSWITCH_TEST_NAME its name. A release build has none of it.
/// </summary>
internal static class TestDisplay
{
#if DEBUG
    private sealed record State(int Current, List<int> Inputs, List<int> NoSignal, List<string> Deaf, List<string>? Unplugged = null, List<string>? Released = null);

    public static string? File => Environment.GetEnvironmentVariable("MONITORSWITCH_TEST");
    public static string? Name => Environment.GetEnvironmentVariable("MONITORSWITCH_TEST_NAME");
    private static int? Own => int.TryParse(Environment.GetEnvironmentVariable("MONITORSWITCH_TEST_OWN"), out int own) ? own : null;
    private static bool Unplugged => Load() is var state && (state.Unplugged?.Contains(Name ?? "") == true || state.Released?.Contains(Name ?? "") == true);
    private static State Load() => JsonSerializer.Deserialize<State>(System.IO.File.ReadAllText(File!))!;

    public static List<DisplayInfo> List() => Own == null || Unplugged ? [] :
        [new DisplayInfo { Name = "Test display", Selector = "test", Manufacturer = "VSC", PeerKey = "5A63-0000", Serial = "1", Inputs = Load().Inputs, Read = Read(), CanControl = Read() != null, OwnInput = Own, OwnInputSure = true }];

    /// <summary>A computer that has released the display sends no signal to its input.</summary>
    public static void Release(bool off)
    {
        var state = Load();
        state = state with { Released = [.. (state.Released ?? []).Where(name => name != Name)], NoSignal = [.. state.NoSignal.Where(input => input != Own)] };
        if (off) { state.Released!.Add(Name!); state.NoSignal.Add(Own!.Value); }
        System.IO.File.WriteAllText(File!, JsonSerializer.Serialize(state));
        System.IO.File.AppendAllText(File + ".log", $"{DateTime.Now:HH:mm:ss} {Name} {(off ? "releases" : "returns")}\n");
    }

    public static int? Read() => Own == null || Unplugged || Load().Deaf.Contains(Name ?? "") ? null : Load().Current;

    public static void Set(int input)
    {
        if (Read() == null) throw new Failure(Texts.Say("Display.NotAccepted"));
        var state = Load();
        if (!state.NoSignal.Contains(input)) System.IO.File.WriteAllText(File!, JsonSerializer.Serialize(state with { Current = input }));
        System.IO.File.AppendAllText(File + ".log", $"{DateTime.Now:HH:mm:ss} {Name} sets {input}\n");
    }
#else
    public static string? File => null;
    public static string? Name => null;
    public static List<DisplayInfo> List() => [];
    public static int? Read() => null;
    public static void Release(bool off) { }
    public static void Set(int input) { }
#endif
}
