using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Markup;

namespace MonitorSwitch.Mac;

/// <summary>
/// The texts of the window: English in Texts.resx, and one more file for each other language. Another language needs its file, a line in
/// <see cref="Languages"/>, its name in the project file, and a folder in Starter/Languages. check-texts.ps1 finds what is missing.
/// </summary>
internal static class Texts
{
    /// <summary>The languages by their own names.</summary>
    public static readonly (string Code, string Name)[] Languages = [("en", "English"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文")];

    private static readonly ResourceManager Resources = new(typeof(Texts));

    private static readonly string OwnOfSystem = OfSystem(); // before anything is chosen here
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(OwnOfSystem);
    public static string Language => Culture.Name;
    public static event Action? Changed;

    /// <param name="language">One of <see cref="Languages"/>; anything else takes the language of the system.</param>
    public static void Choose(string? language)
    {
        Culture = CultureOf(language) ?? CultureInfo.GetCultureInfo(OwnOfSystem);
        // For the texts of OpenAvalon, such as the buttons of a message.
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
        Changed?.Invoke();
    }

    public static CultureInfo? CultureOf(string? language) => Languages.Any(known => known.Code == language) ? CultureInfo.GetCultureInfo(language!) : null;

    public static string Get(string name, params object[] parts) => new Said(name, parts).ToString();

    /// <summary>For a text that is shown later, or on another computer, whose language may be another one.</summary>
    public static Said Say(string name, params object[] parts) => new(name, parts);

    public static string List(IEnumerable<string> names) => string.Join(Get("List.Separator"), names);

    public static string Find(string name, CultureInfo culture) => Resources.GetString(name, culture) ?? name;

    /// <summary>The first of the languages the user has chosen in the system that is here as well.</summary>
    private static string OfSystem()
    {
        foreach (string wanted in OperatingSystem.IsMacOS() ? PreferredOnMac() : [CultureInfo.CurrentUICulture.Name])
            if (Nearest(wanted) is { } found) return found;
        return "en";
    }

    /// <summary>"zh-TW", "zh-HK" and "zh-Hant-US" are Traditional Chinese, all other Chinese is Simplified.</summary>
    public static string? Nearest(string language)
    {
        string[] parts = language.Split('-', '_');
        return parts[0] switch
        {
            "en" => "en",
            "zh" => parts.Contains("Hant") || !parts.Contains("Hans") && parts.Any(part => part is "TW" or "HK" or "MO") ? "zh-Hant" : "zh-Hans",
            _ => null,
        };
    }

    // .NET knows only the region of a Mac, not the order of its languages.
    private static List<string> PreferredOnMac()
    {
        var found = new List<string>();
        IntPtr list = CFLocaleCopyPreferredLanguages();
        if (list == IntPtr.Zero) return found;
        for (nint i = 0; i < CFArrayGetCount(list); i++)
        {
            var buffer = new byte[64];
            if (CFStringGetCString(CFArrayGetValueAtIndex(list, i), buffer, buffer.Length, 0x08000100)) found.Add(System.Text.Encoding.UTF8.GetString(buffer).TrimEnd('\0'));
        }
        CFRelease(list);
        return found;
    }

    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CF)] private static extern IntPtr CFLocaleCopyPreferredLanguages();
    [DllImport(CF)] private static extern nint CFArrayGetCount(IntPtr list);
    [DllImport(CF)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr list, nint index);
    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, nint length, uint encoding);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);
}

/// <summary>A text by its name, with what belongs in it, so that it can still be said in any language.</summary>
internal sealed class Said(string name, params object[] parts) : IEquatable<Said>
{
    public static readonly Said Nothing = new("");
    private bool isPlain;

    /// <summary>What another program or computer has said, in whatever language it did.</summary>
    public static implicit operator Said(string text) => text.Length == 0 ? Nothing : new Said(text) { isPlain = true };
    public static implicit operator string(Said said) => said.ToString();

    public static Said Of(Exception exception) => exception is Failure failure ? failure.What : exception.Message;

    public bool IsEmpty => name.Length == 0;

    public string In(CultureInfo culture)
    {
        if (isPlain || IsEmpty) return name;
        string text = Texts.Find(name, culture);
        return parts.Length == 0 ? text : string.Format(culture, text, [.. parts.Select(part => part is Said said ? said.In(culture) : part)]);
    }

    public override string ToString() => In(Texts.Culture);
    public bool Equals(Said? other) => other != null && other.In(CultureInfo.InvariantCulture) == In(CultureInfo.InvariantCulture);
    public override bool Equals(object? other) => Equals(other as Said);
    public override int GetHashCode() => In(CultureInfo.InvariantCulture).GetHashCode();
}

/// <summary>Something that went wrong, for the user to read.</summary>
internal sealed class Failure(Said what) : InvalidOperationException
{
    public Said What { get; } = what;
    public override string Message => What;
}

/// <summary>{local:Localize Name} in XAML. The text changes together with the language.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocalizeExtension(string name) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => new Binding(nameof(Text.Value)) { Source = new Text(name), Mode = BindingMode.OneWay }.ProvideValue(services);

    // For the window, which stays as long as the program.
    private sealed class Text : INotifyPropertyChanged
    {
        private readonly string name;
        public Text(string name)
        {
            this.name = name;
            Texts.Changed += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
        public string Value => Texts.Get(name);
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

/// <summary>The systems of a device that is not one of macOS, Windows and Linux. The settings have them in these words since the first version.</summary>
internal static class DeviceType
{
    public const string Unknown = "未知", Console = "游戏机", Other = "其他";

    public static string NameOf(string type) => type switch { Unknown => Texts.Get("Device.Unknown"), Console => Texts.Get("Device.Console"), Other => Texts.Get("Device.Other"), _ => type };
}
