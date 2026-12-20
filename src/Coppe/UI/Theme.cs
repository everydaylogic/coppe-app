using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Coppe.Core;
using Coppe.Windows;
using Microsoft.Win32;

namespace Coppe.UI
{
    /// <summary>
    /// 画面の色。明るい色は Styles.xaml にあり、暗くするときはここの色で置き換える。
    /// 画面は色を DynamicResource で使っているので、置き換えるとすぐに描き直される。
    /// </summary>
    internal static class Theme
    {
        // 暗いときの色（#AARRGGBB）。焼いたパンの茶色に寄せる。名前と明るいときの色は Styles.xaml にある
        private static readonly (string Key, uint Dark)[] DarkColors =
        {
            ("Ink", 0xFFF2EAE2),
            ("Ink2", 0xFFCDC2B6),
            ("Sub", 0xFFAB9E92),
            ("Faint", 0xFF948779),
            ("Hush", 0xFF85786D),
            ("Paper", 0xFF211D1A),
            ("Surface", 0xFF2A2420),
            ("Line", 0xFF3A332D),
            ("LineSoft", 0xFF2F2925),
            ("Rule", 0xFF4A4038),
            ("Soft", 0xFF322B26),
            ("Well", 0xFF2C2622),
            ("SoftHover", 0xFF3F3730),
            ("Down", 0xFF4C4239),
            ("Outline", 0xFF76695F),
            ("Edge", 0xFF5A5047),
            ("PopEdge", 0xFF4A4139),
            ("Frame", 0xFF4A4139),
            ("Pick", 0xFF553B26),
            ("Brand", 0xFFE0A866),
            ("OnBrand", 0xFF2A1A0E),
            ("Link", 0xFF7FAAF0),
            ("Danger", 0xFFF2998B),
            ("DangerSoft", 0xFF4A2622),
            ("Error", 0xFFF2998B),
            ("Ok", 0xFF8BCB97),
            ("Warn", 0xFF3A2C1E),
            ("WarnInk", 0xFFF0C58E),
            ("Scrim", 0x80000000),
            ("Toast", 0xFFF2E6D8),
            ("ToastInk", 0xFF2A1A0E),
            ("ToastHint", 0xFF7A6656),
            ("ToastButton", 0xFF88512B),
            ("ToastButtonInk", 0xFFFFFFFF),
            ("Tint11", 0x14FFFFFF),
            ("Tint1A", 0x1CFFFFFF),
            ("Tint24", 0x24FFFFFF),
            ("Tint29", 0x29FFFFFF),
            ("Tint30", 0x30FFFFFF),
            ("Tint40", 0x40FFFFFF),
            ("TileText", 0xFF2C3440),
            ("GlyphText", 0xFFA9BDD9),
            ("TileUrl", 0xFF22384A),
            ("GlyphUrl", 0xFF84BCE8),
            ("TileFiles", 0xFF3E3220),
            ("GlyphFiles", 0xFFE3B565),
            ("TileSnippet", 0xFF3E2C20),
            ("GlyphSnippet", 0xFFE0A866),
            ("TileImage", 0xFF23392A),
            ("GlyphImage", 0xFF8BCB97),
            ("GlyphAll", 0xFFAB9E92),
        };

        // 行のアイコンを色なしにするときの、地と絵の色（明るいとき、暗いとき）
        private static readonly string[] Tiles = { "TileText", "TileUrl", "TileFiles", "TileSnippet", "TileImage" };
        private static readonly string[] Glyphs = { "GlyphText", "GlyphUrl", "GlyphFiles", "GlyphSnippet", "GlyphImage" };
        private const uint PlainTileLight = 0xFFEEF1F4, PlainGlyphLight = 0xFF4A5563, PlainTileDark = 0xFF322B26, PlainGlyphDark = 0xFFAB9E92;

        private static bool? _dark;
        private static bool _plainIcons;

        public static bool IsDark => _dark == true;

        /// <summary>色が変わったとき。Windows の枠など、WPF の外の色を合わせるため。</summary>
        public static event Action Changed;

        /// <summary>
        /// 設定に合わせて色を決める。「Windows に合わせる」なら、Windows の今の色を見る。
        /// plainIcons は、行のアイコンを色なしにするか（お試しの設定）。
        /// </summary>
        public static void Apply(ThemeChoice choice, bool plainIcons = false)
        {
            bool dark = choice == ThemeChoice.Dark || (choice == ThemeChoice.System && WindowsIsDark());
            if (_dark == dark && _plainIcons == plainIcons) return;
            ResourceDictionary resources = Application.Current.Resources;
            foreach (var (key, darkColor) in DarkColors)
            {
                // 明るいときは Styles.xaml の色をそのまま使う
                if (!dark) { resources.Remove(key); continue; }
                resources[key] = Brush(darkColor);
            }
            if (plainIcons)
            {
                foreach (string key in Tiles) resources[key] = Brush(dark ? PlainTileDark : PlainTileLight);
                foreach (string key in Glyphs) resources[key] = Brush(dark ? PlainGlyphDark : PlainGlyphLight);
            }
            _dark = dark;
            _plainIcons = plainIcons;
            Changed?.Invoke();
        }

        private static SolidColorBrush Brush(uint argb)
        {
            var brush = new SolidColorBrush(ToColor(argb));
            brush.Freeze();
            return brush;
        }

        /// <summary>Windows の「アプリのモード」が暗いか。</summary>
        public static bool WindowsIsDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
            }
            catch (Exception e) when (e is System.Security.SecurityException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Windows の色が変わった知らせか（WM_SETTINGCHANGE の "ImmersiveColorSet"）。</summary>
        public static bool IsColorChange(int msg, IntPtr lParam)
        {
            return msg == Native.WM_SETTINGCHANGE && lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet";
        }

        /// <summary>題名のある窓の、題名の帯も同じ色にする。開いている間に変わったときも合わせる。</summary>
        public static void Follow(Window window)
        {
            void Paint()
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int on = IsDark ? 1 : 0;
                Native.DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));     // DWMWA_USE_IMMERSIVE_DARK_MODE
            }
            window.SourceInitialized += (s, e) => Paint();
            Changed += Paint;
            window.Closed += (s, e) => Changed -= Paint;
        }

        /// <summary>DWM に渡す色（並びは BGR）。</summary>
        public static int Bgr(string key)
        {
            Color c = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
            return c.R | c.G << 8 | c.B << 16;
        }

        private static Color ToColor(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }
}
