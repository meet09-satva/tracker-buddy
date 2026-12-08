using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TrackerBuddy;

record Palette(Color Bg, Color Window, Color Border, Color Fg, Color Sub, Color Faint, Color Track, Color Field, Color Header,
    Color Green, Color Orange, Color Red, Color Blue, Color Accent, Color Purple, Color Button,
    Color Card, Color Line, Color Brand, Color BrandInk);

// One place for every color. "System" follows the Windows app theme (Settings → Personalization → Colors).
static class Theme
{
    static readonly Palette DarkP = new(
        Bg: Color.FromArgb(28, 28, 32), Window: Color.FromArgb(32, 32, 36), Border: Color.FromArgb(64, 64, 72),
        Fg: Color.FromArgb(242, 242, 246), Sub: Color.FromArgb(158, 158, 170), Faint: Color.FromArgb(105, 105, 115),
        Track: Color.FromArgb(54, 54, 62), Field: Color.FromArgb(45, 45, 52), Header: Color.FromArgb(45, 45, 52),
        Green: Color.FromArgb(108, 203, 95), Orange: Color.FromArgb(255, 170, 68), Red: Color.FromArgb(255, 99, 99),
        Blue: Color.FromArgb(96, 205, 255), Accent: Color.FromArgb(0, 183, 195), Purple: Color.FromArgb(167, 139, 250),
        Button: Color.FromArgb(0, 120, 212),
        Card: Color.FromArgb(42, 42, 47), Line: Color.FromArgb(54, 54, 61), Brand: Color.FromArgb(52, 255, 160), BrandInk: Color.FromArgb(6, 33, 15));

    static readonly Palette LightP = new(
        Bg: Color.FromArgb(250, 250, 252), Window: Color.FromArgb(243, 243, 246), Border: Color.FromArgb(206, 206, 214),
        Fg: Color.FromArgb(28, 28, 32), Sub: Color.FromArgb(92, 92, 104), Faint: Color.FromArgb(138, 138, 148),
        Track: Color.FromArgb(224, 224, 230), Field: Color.FromArgb(255, 255, 255), Header: Color.FromArgb(228, 228, 234),
        Green: Color.FromArgb(34, 150, 60), Orange: Color.FromArgb(200, 110, 0), Red: Color.FromArgb(205, 45, 45),
        Blue: Color.FromArgb(0, 110, 200), Accent: Color.FromArgb(0, 135, 145), Purple: Color.FromArgb(118, 84, 226),
        Button: Color.FromArgb(0, 103, 192),
        Card: Color.White, Line: Color.FromArgb(227, 229, 234), Brand: Color.FromArgb(15, 184, 116), BrandInk: Color.White);

    // "Pink": blush pink by day (Windows light), plum + neon pink by night (Windows dark).
    static readonly Palette PinkNightP = DarkP with
    {
        Bg = Color.FromArgb(28, 12, 22), Window = Color.FromArgb(32, 14, 26), Border = Color.FromArgb(80, 40, 64),
        Fg = Color.FromArgb(255, 240, 248), Sub = Color.FromArgb(217, 168, 196), Faint = Color.FromArgb(150, 100, 130),
        Track = Color.FromArgb(60, 30, 50), Field = Color.FromArgb(50, 22, 40), Header = Color.FromArgb(50, 22, 40),
        Accent = Color.FromArgb(255, 45, 149), Purple = Color.FromArgb(199, 125, 255), Button = Color.FromArgb(230, 0, 122),
        Card = Color.FromArgb(44, 18, 36), Line = Color.FromArgb(66, 30, 54), Brand = Color.FromArgb(255, 45, 149), BrandInk = Color.FromArgb(40, 0, 20),
    };

    static readonly Palette PinkDayP = LightP with
    {
        Bg = Color.FromArgb(255, 240, 247), Window = Color.FromArgb(255, 232, 243), Border = Color.FromArgb(240, 190, 215),
        Fg = Color.FromArgb(61, 11, 42), Sub = Color.FromArgb(122, 42, 92), Faint = Color.FromArgb(170, 110, 145),
        Track = Color.FromArgb(248, 214, 232), Header = Color.FromArgb(250, 222, 236),
        Accent = Color.FromArgb(230, 0, 122), Purple = Color.FromArgb(155, 61, 255), Button = Color.FromArgb(230, 0, 122),
        Line = Color.FromArgb(248, 212, 230), Brand = Color.FromArgb(230, 0, 122),
    };

    public static Palette P { get; private set; } = DarkP;
    public static bool IsDark => P == DarkP || P == PinkNightP;
    public static bool IsPink => P == PinkNightP || P == PinkDayP;

    // Brand colour for text: the light green is too pale on white, so light mode uses a deeper one.
    public static Color BrandText => IsDark || IsPink ? P.Brand : Color.FromArgb(11, 143, 90);

    public static void Apply(string mode)
    {
        P = mode switch
        {
            "Light" => LightP,
            "Dark" => DarkP,
            "Live" => LightP, // windows stay light; the island follows the clock
            "Pink" => SystemLight() ? PinkDayP : PinkNightP,
            _ => SystemLight() ? LightP : DarkP,
        };
        Island.Skin(mode == "Live" ? "Live" : IsPink ? IsDark ? "PinkNight" : "PinkDay" : IsDark ? "Classic" : "Day");
    }

    static bool SystemLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1; }
        catch { return false; }
    }

    // Dark or light title bar to match (DWMWA_USE_IMMERSIVE_DARK_MODE; ignored on old Windows 10).
    public static void TitleBar(Form f)
    {
        var dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(f.Handle, 20, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
