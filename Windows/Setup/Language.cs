using System.Runtime.InteropServices;

namespace MonitorSwitch.Setup;

/// <summary>The texts in English, Simplified and Traditional Chinese. The program itself has them in resource files, see macOS/Languages.</summary>
internal static class Language
{
    [DllImport("kernel32")] private static extern ushort GetUserDefaultUILanguage();

    // 0 English, 1 Simplified, 2 Traditional: Taiwan, Hong Kong and Macau.
    private static readonly int chosen = GetUserDefaultUILanguage() is var id && (id & 0x3FF) != 4 ? 0 : id is 0x0404 or 0x0C04 or 0x1404 or 0x7C04 ? 2 : 1;

    public static string Say(string english, string simplified, string traditional) => chosen switch { 0 => english, 1 => simplified, _ => traditional };
}
