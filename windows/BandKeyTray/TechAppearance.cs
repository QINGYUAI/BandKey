using System.Drawing;
using Microsoft.Win32;

namespace BandKeyTray;

internal enum TechTheme
{
    Dawn,
    Night,
    Blueprint
}

internal sealed record TechColorPalette(
    Color Background,
    Color BackgroundSoft,
    Color Surface,
    Color SurfaceAlt,
    Color Field,
    Color Border,
    Color BorderSoft,
    Color Mint,
    Color MintDeep,
    Color Cyan,
    Color CyanDeep,
    Color Violet,
    Color VioletBright,
    Color Text,
    Color Muted,
    Color Dim,
    Color Success,
    Color Warning,
    Color Danger,
    Color Ready,
    Color Identity,
    Color Waiting,
    Color AccentInk,
    Color AccentSoft);

internal static class TechAppearance
{
    private const string RegistryPath = @"Software\BandKey\Tray";
    private const string RegistryValue = "Theme";

    private static readonly TechColorPalette Dawn = new(
        Html("E8EFEB"), Html("F3F7F4"), Html("FBFCFA"), Html("EFF4F0"), Html("F4F7F4"),
        Html("CAD8D0"), Html("D8E2DB"), Html("18745A"), Html("145B48"),
        Html("18745A"), Html("145B48"), Html("6659B8"), Html("584BB0"),
        Html("17241E"), Html("64766D"), Html("87968E"), Html("287759"),
        Html("A35E27"), Html("B5475B"), Html("287759"), Html("6659B8"),
        Html("A35E27"), Color.White, Html("E3F2E9"));

    private static readonly TechColorPalette Night = new(
        Html("0C1317"), Html("10191D"), Html("121D21"), Html("19272B"), Html("10191D"),
        Html("2A3B3E"), Html("223236"), Html("62DDBD"), Html("41B99A"),
        Html("62DDBD"), Html("41B99A"), Html("8C7BFF"), Html("7C5CFF"),
        Html("EAF3EF"), Html("92A6A1"), Html("6F817C"), Html("71E1BE"),
        Html("F2B978"), Html("FF6B81"), Html("71E1BE"), Html("8C7BFF"),
        Html("F2B978"), Html("08241D"), Html("1B3934"));

    private static readonly TechColorPalette Blueprint = new(
        Html("111A2B"), Html("152138"), Html("19263D"), Html("22334F"), Html("17243A"),
        Html("364865"), Html("2C3B56"), Html("A5BDFF"), Html("829EEC"),
        Html("A5BDFF"), Html("829EEC"), Html("B5A4FF"), Html("93A8F6"),
        Html("F0F3FA"), Html("A0B1CF"), Html("7489AE"), Html("A5BDFF"),
        Html("F1C47E"), Html("FF91AA"), Html("A5BDFF"), Html("B5A4FF"),
        Html("F1C47E"), Html("13264C"), Html("293B5E"));

    private static TechTheme _current = TechTheme.Night;

    public static TechTheme Current => _current;
    public static TechColorPalette Palette => _current switch
    {
        TechTheme.Dawn => Dawn,
        TechTheme.Blueprint => Blueprint,
        _ => Night
    };

    public static void Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
            if (Enum.TryParse(key?.GetValue(RegistryValue) as string, ignoreCase: true, out TechTheme saved)
                && Enum.IsDefined(typeof(TechTheme), saved))
            {
                _current = saved;
            }
        }
        catch
        {
            _current = TechTheme.Night;
        }
    }

    public static void Select(TechTheme theme)
    {
        _current = theme;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
            key?.SetValue(RegistryValue, theme.ToString(), RegistryValueKind.String);
        }
        catch
        {
            // Appearance preference failures must not prevent the tray from running.
        }
    }

    public static string Label(TechTheme theme) => theme switch
    {
        TechTheme.Dawn => "晨雾·清晰",
        TechTheme.Blueprint => "蓝图·精密",
        _ => "夜航·克制"
    };

    private static Color Html(string value) => ColorTranslator.FromHtml("#" + value);
}
