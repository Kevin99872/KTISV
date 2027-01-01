using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace KTISV.Services
{
    /// <summary>自己畫的控制項(電平表、波形、EQ 曲線)用的顏色。</summary>
    public sealed record ControlPalette(
        IBrush Surface, IBrush Track, IBrush Idle, IBrush Accent, IBrush AccentFill,
        IBrush Unplayed, IBrush Vocal, IBrush VocalUnplayed, IBrush Strong, Color Ink);

    /// <summary>
    /// 外觀設定 → 應用程式資源。XAML 一律用 <c>{DynamicResource Ktisv.*}</c>,
    /// 這裡換掉資源,畫面就跟著換,不必重開。
    /// </summary>
    public static class AppTheme
    {
        /// <summary>強調色,順序就是設定頁色票的順序。</summary>
        public static readonly string[] Accents =
            ["#3b82f6", "#8b5cf6", "#10b981", "#f97316", "#ec4899", "#06b6d4"];

        /// <summary>介面縮放倍率。</summary>
        public static readonly double[] Scales = [0.9, 1.0, 1.1, 1.25];

        private static UiSettings _settings = new();
        private static Application? _app;

        public static ControlPalette Controls { get; private set; } = Build(true, 0, Color.Parse(Accents[0]));

        /// <summary>極光背景的光暈顏色。空陣列 = 這個色調不畫光暈。</summary>
        public static Color[] Aurora { get; private set; } = [];

        /// <summary>「極光紫藍」色調的索引,也是預設值。</summary>
        public const int AuroraTone = 3;

        public static event Action? Changed;

        public static void Apply(UiSettings settings)
        {
            _settings = settings;
            if (_app is null)
            {
                _app = Application.Current;
                if (_app is null) return;                       // 單元測試 / 設計工具
                // 「跟隨系統」時,系統切換深淺色也要跟著換
                _app.ActualThemeVariantChanged += (_, _) => Refresh();
            }

            _app.RequestedThemeVariant = settings.Theme switch
            {
                0 => ThemeVariant.Default,
                2 => ThemeVariant.Light,
                _ => ThemeVariant.Dark,
            };
            Refresh();
        }

        private static void Refresh()
        {
            if (_app is null) return;
            var s = _settings;
            var dark = _app.ActualThemeVariant != ThemeVariant.Light;
            var accent = Color.Parse(Accents[Clamp(s.Accent, Accents.Length)]);
            var tone = Clamp(s.Tone, 4);
            var aurora = tone == AuroraTone;
            var r = _app.Resources;

            void Brush(string key, string color) => r["Ktisv." + key] = new SolidColorBrush(Color.Parse(color));
            void Pick(string key, string onDark, string onLight) => Brush(key, dark ? onDark : onLight);

            // 底色:深色有三種色調,淺色只有一種
            // 極光色調的面板是半透明的,讓後面流動的光透上來;文字底下仍然夠暗才好讀
            var (window, bar, status, card, panel, inset, border) = !dark
                ? aurora
                    ? ("#eceaff", "#b8ffffff", "#a6ffffff", "#b8ffffff", "#8cf1efff", "#99fbfaff", "#40766bd6")
                    : ("#eef1f6", "#ffffff", "#e6eaf1", "#ffffff", "#f3f5f9", "#f7f8fb", "#d9dee8")
                : tone switch
                {
                    AuroraTone => ("#0a0820", "#8c100d2c", "#8c0b0922", "#94151236", "#4d3a3580", "#80100d2c", "#3d8f86ff"),
                    1 => ("#000000", "#07080a", "#000000", "#0d0e11", "#15171b", "#08090b", "#22252b"),
                    2 => ("#0c1120", "#111829", "#0a0e1a", "#141c30", "#1b2540", "#0f1627", "#26314f"),
                    _ => ("#121418", "#181b21", "#0f1114", "#1b1e25", "#232730", "#15171c", "#2b303a"),
                };
            Brush("Window", window); Brush("Bar", bar); Brush("StatusBar", status);
            Brush("Card", card); Brush("Panel", panel); Brush("Inset", inset); Brush("Border", border);

            Pick("TextStrong", "#eef3f9", "#141922");
            Pick("Text", "#cbd5e1", "#2b3342");
            Pick("TextMuted", "#94a0b0", "#4f5a6b");
            Pick("TextFaint", "#75808f", "#6a7484");
            Pick("Good", "#8fd19e", "#1d7a3a");
            Pick("Bad", "#f3a6a6", "#b42318");
            Pick("Warn", "#f0c674", "#8a5a00");
            Pick("Amber", "#d9aa78", "#96561a");
            Pick("Info", "#82b8f5", "#1d5fae");
            Pick("BadBg", "#3a1f22", "#fdeaea");
            Pick("WarnBg", "#3a2c12", "#fdf1d8");
            Pick("InfoBg", "#182538", "#e8f1fd");

            // Fluent 預設的摺疊區是純黑塊、淺色按鈕偏重,換成和卡片同一套底色
            Pick("Button", aurora ? "#59453f8f" : "#2c313b", aurora ? "#d9dcd6fb" : "#e4e8f0");
            Pick("ButtonHover", aurora ? "#8c5a52b8" : "#363c48", aurora ? "#ffcfc6fa" : "#d8dee9");
            foreach (var key in new[] { "ExpanderHeaderBackground", "ExpanderContentBackground", "ButtonBackground" })
                r[key] = r[key == "ButtonBackground" ? "Ktisv.Button" : "Ktisv.Panel"];
            r["ButtonBackgroundPointerOver"] = r["Ktisv.ButtonHover"];
            r["ButtonBackgroundPressed"] = r["Ktisv.Button"];
            r["ExpanderHeaderBorderBrush"] = r["Ktisv.Border"];
            r["ExpanderContentBorderBrush"] = r["Ktisv.Border"];

            // 主要按鈕:強調色往藍色過渡
            var partner = Mix(accent, Color.Parse("#3b82f6"), 0.75);
            r["Ktisv.AccentGradient"] = Gradient(accent, partner);
            r["Ktisv.AccentGradientHover"] = Gradient(Mix(accent, Colors.White, 0.15), Mix(partner, Colors.White, 0.15));
            r["Ktisv.NavSelected"] = Gradient(WithAlpha(accent, 0x66), WithAlpha(partner, 0x2e));
            r["Ktisv.Scrim"] = new SolidColorBrush(Color.Parse(dark ? "#b30a0820" : "#b3eceaff"));
            // 精靈蓋在內容上面,底必須幾乎不透明才不會和後面的字混在一起
            r["Ktisv.Dialog"] = new SolidColorBrush(Color.Parse(
                !dark ? "#fbfaff" : aurora ? "#171439" : card));

            byte A(int onDark, int onLight) => (byte)(dark ? onDark : onLight);
            Aurora = !aurora ? [] :
            [
                WithAlpha(accent, A(0x8c, 0x66)),
                WithAlpha(Color.Parse("#2563eb"), A(0x80, 0x4d)),
                WithAlpha(Color.Parse("#4f46e5"), A(0x8c, 0x4d)),
                WithAlpha(Color.Parse("#06b6d4"), A(0x3d, 0x33)),
            ];

            var accentText = dark ? Mix(accent, Colors.White, 0.40) : Mix(accent, Colors.Black, 0.25);
            r["Ktisv.Accent"] = new SolidColorBrush(accent);
            r["Ktisv.AccentHover"] = new SolidColorBrush(Mix(accent, Colors.White, 0.15));
            r["Ktisv.AccentPressed"] = new SolidColorBrush(Mix(accent, Colors.Black, 0.18));

            // 按鈕向外發散的光:靜止、滑過、按下。三組的層數一樣,過場才能一層對一層地漸變
            BoxShadows Glow(byte near, double nearBlur, byte far, double farBlur) => BoxShadows.Parse(
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"0 0 {nearBlur} 0 #{near:x2}{accent.R:x2}{accent.G:x2}{accent.B:x2}, 0 0 {farBlur} 2 #{far:x2}{accent.R:x2}{accent.G:x2}{accent.B:x2}"));
            r["Ktisv.GlowNone"] = Glow(0, 0, 0, 0);
            r["Ktisv.GlowSoft"] = Glow(0x70, 12, 0x30, 22);
            r["Ktisv.GlowAccent"] = Glow(0x90, 12, 0x40, 24);
            r["Ktisv.GlowStrong"] = Glow(0xd0, 16, 0x70, 34);
            r["Ktisv.GlowPressed"] = Glow(0xff, 8, 0x60, 16);
            r["Ktisv.AccentText"] = new SolidColorBrush(accentText);

            // Fluent 控制項(滑桿、勾選框、分頁指示線…)吃的是這一組
            r["SystemAccentColor"] = accent;
            r["SystemAccentColorLight1"] = Mix(accent, Colors.White, 0.18);
            r["SystemAccentColorLight2"] = Mix(accent, Colors.White, 0.34);
            r["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.50);
            r["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.15);
            r["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.30);
            r["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.45);

            var (control, cardRadius, panelRadius) = Clamp(s.Corners, 3) switch
            {
                0 => (0d, 0d, 0d),
                2 => (10d, 18d, 14d),
                _ => (6d, 12d, 9d),
            };
            r["ControlCornerRadius"] = new CornerRadius(control);
            r["OverlayCornerRadius"] = new CornerRadius(panelRadius);
            r["Ktisv.CardRadius"] = new CornerRadius(cardRadius);
            r["Ktisv.PanelRadius"] = new CornerRadius(panelRadius);
            r["Ktisv.PillRadius"] = new CornerRadius(control == 0 ? 0 : 18);

            var (cardPad, panelPad, tabPad) = Clamp(s.Density, 3) switch
            {
                0 => (10d, 7d, 6d),
                2 => (22d, 15d, 13d),
                _ => (16d, 11d, 10d),
            };
            r["Ktisv.CardPadding"] = new Thickness(cardPad);
            r["Ktisv.PanelPadding"] = new Thickness(panelPad);
            r["Ktisv.TabPadding"] = new Thickness(16, tabPad);

            // 模糊陰影每次重畫都很貴,背景會動的時候整個畫面一直重畫,所以不用陰影
            r["Ktisv.CardShadow"] = BoxShadows.Parse(aurora ? "0 0 0 0 #00000000" : dark ? "0 2 10 0 #30000000" : "0 2 12 0 #1a1f2a44");

            Controls = Build(dark, tone, accent);
            Changed?.Invoke();
        }

        private static ControlPalette Build(bool dark, int tone, Color accent)
        {
            static IBrush B(string c) => new SolidColorBrush(Color.Parse(c));
            var surface = !dark ? "#e9edf4" : tone switch { 1 => "#0b0c0f", 2 => "#172036", AuroraTone => "#66100d2c", _ => "#1d2027" };
            return new ControlPalette(
                Surface: B(surface),
                Track: B(dark ? "#262a32" : "#dde2ec"),
                Idle: B(dark ? "#3a3f48" : "#c3cad6"),
                Accent: new SolidColorBrush(accent),
                AccentFill: new SolidColorBrush(Color.FromArgb(0x30, accent.R, accent.G, accent.B)),
                Unplayed: B(dark ? "#3d444f" : "#b9c1ce"),
                Vocal: B(dark ? "#f0c674" : "#c98a12"),
                VocalUnplayed: B(dark ? "#5a503c" : "#e3d2ab"),
                Strong: B(dark ? "#eef3f9" : "#1b212c"),
                Ink: dark ? Colors.White : Colors.Black);
        }

        private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

        private static IBrush Gradient(Color from, Color to) => new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(from, 0), new GradientStop(to, 1) },
        };

        private static int Clamp(int value, int count) => Math.Clamp(value, 0, count - 1);

        private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }
}
