using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    public enum AppTheme
    {
        Dark,
        Light
    }

    /// <summary>
    /// Runtime Light/Dark theme engine. Recolors the shared brushes declared in App.xaml in place,
    /// so every StaticResource/DynamicResource consumer updates without reloading views.
    /// Palettes: Dark = ADT Telemetry Dark Slate, Light = ADT Paper &amp; Ink. Cobalt is the single interactive accent.
    /// </summary>
    public static class ThemeService
    {
        private const string RegistryPath = @"Software\WinGovernor";
        private const string RegistryValue = "Theme";

        public static AppTheme Current { get; private set; } = AppTheme.Dark;
        public static event Action<AppTheme>? ThemeChanged;

        private static readonly Dictionary<string, string> Dark = new()
        {
            ["BgDark"] = "#0A0D12",
            ["BgSidebar"] = "#0F141C",
            ["BgCard"] = "#141923",
            ["BgCardHover"] = "#19202C",
            ["BgCardSubtle"] = "#0C1017",
            ["BgSurface"] = "#19202C",
            ["BgCardActive"] = "#16223A",
            ["BorderSubtle"] = "#1E2736",
            ["BorderCard"] = "#1E2736",
            ["BorderCardHover"] = "#2D3A50",
            ["BorderCardActive"] = "#3B4A63",
            ["AccentPrimary"] = "#3B82F6",
            ["AccentPrimaryHover"] = "#60A5FA",
            ["AccentPrimaryDark"] = "#1D4ED8",
            ["AccentFill"] = "#2563EB",
            ["AccentFillHover"] = "#1D4ED8",
            ["AccentCyan"] = "#D4A85A",
            ["AccentBlue"] = "#60A5FA",
            ["AccentIndigo"] = "#5B7BB4",
            ["AccentPurple"] = "#5B7BB4",
            ["AccentGreen"] = "#22C55E",
            ["AccentYellow"] = "#EAB308",
            ["AccentOrange"] = "#F59E0B",
            ["AccentRed"] = "#EF4444",
            ["BadgeBgPrimary"] = "#0F1F3A",
            ["BadgeBorderPrimary"] = "#1E3A66",
            ["BadgeBgSuccess"] = "#0B2618",
            ["BadgeBorderSuccess"] = "#14532D",
            ["BadgeBgWarning"] = "#2A1F0A",
            ["BadgeBorderWarning"] = "#5C4310",
            ["BadgeBgDanger"] = "#2A1215",
            ["BadgeBorderDanger"] = "#5C1F24",
            ["BadgeBgInfo"] = "#121A2B",
            ["BadgeBorderInfo"] = "#26344D",
            ["BadgeBgDefault"] = "#141923",
            ["BadgeBorderDefault"] = "#1E2736",
            ["TextPrimary"] = "#F1F5F9",
            ["TextSecondary"] = "#94A3B8",
            ["TextMuted"] = "#808A99",
            ["TextDisabled"] = "#5B6575",
            ["DangerHoverBg"] = "#3A161B",
            ["ScrollThumb"] = "#2D3A50",
            ["ScrollThumbHover"] = "#3B4A63"
        };

        private static readonly Dictionary<string, string> Light = new()
        {
            ["BgDark"] = "#F6F4EF",
            ["BgSidebar"] = "#EFECE5",
            ["BgCard"] = "#FFFFFF",
            ["BgCardHover"] = "#F1EDE5",
            ["BgCardSubtle"] = "#FAF8F4",
            ["BgSurface"] = "#FFFFFF",
            ["BgCardActive"] = "#E8EEFB",
            ["BorderSubtle"] = "#E6E1D6",
            ["BorderCard"] = "#DED8CB",
            ["BorderCardHover"] = "#C9C1B0",
            ["BorderCardActive"] = "#A89F8C",
            ["AccentPrimary"] = "#1D4ED8",
            ["AccentPrimaryHover"] = "#1E40AF",
            ["AccentPrimaryDark"] = "#1E3A8A",
            ["AccentFill"] = "#2563EB",
            ["AccentFillHover"] = "#1D4ED8",
            ["AccentCyan"] = "#7A5718",
            ["AccentBlue"] = "#1D4ED8",
            ["AccentIndigo"] = "#4F6AA8",
            ["AccentPurple"] = "#4F6AA8",
            ["AccentGreen"] = "#166534",
            ["AccentYellow"] = "#854D0E",
            ["AccentOrange"] = "#92400E",
            ["AccentRed"] = "#B91C1C",
            ["BadgeBgPrimary"] = "#DBE6FB",
            ["BadgeBorderPrimary"] = "#A9C1F2",
            ["BadgeBgSuccess"] = "#DCF2E3",
            ["BadgeBorderSuccess"] = "#A3D9B4",
            ["BadgeBgWarning"] = "#FBF0D6",
            ["BadgeBorderWarning"] = "#E8CF8F",
            ["BadgeBgDanger"] = "#FBE0E0",
            ["BadgeBorderDanger"] = "#EDA9A9",
            ["BadgeBgInfo"] = "#E3EAF6",
            ["BadgeBorderInfo"] = "#B8C8E6",
            ["BadgeBgDefault"] = "#EFEBE3",
            ["BadgeBorderDefault"] = "#DED8CB",
            ["TextPrimary"] = "#141518",
            ["TextSecondary"] = "#4A4C52",
            ["TextMuted"] = "#5F626A",
            ["TextDisabled"] = "#8A8C92",
            ["DangerHoverBg"] = "#F5D5D5",
            ["ScrollThumb"] = "#C9C1B0",
            ["ScrollThumbHover"] = "#A89F8C"
        };

        /// <summary>Applies the saved theme, or follows the Windows app theme on first run.</summary>
        public static void Initialize()
        {
            AppTheme theme = LoadSaved() ?? DetectSystemTheme();
            Apply(theme, persist: false);
        }

        public static void Toggle() => Apply(Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark, persist: true);

        public static void Apply(AppTheme theme, bool persist)
        {
            var app = Application.Current;
            if (app == null) return;

            var palette = theme == AppTheme.Dark ? Dark : Light;
            foreach (var kv in palette)
            {
                var color = (Color)ColorConverter.ConvertFromString(kv.Value);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                app.Resources[kv.Key] = brush;
            }

            Current = theme;
            if (persist) Save(theme);
            ThemeChanged?.Invoke(theme);
        }

        private static AppTheme DetectSystemTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0 ? AppTheme.Dark : AppTheme.Light;
            }
            catch { }
            return AppTheme.Dark;
        }

        private static AppTheme? LoadSaved()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
                if (key?.GetValue(RegistryValue) is string s && Enum.TryParse<AppTheme>(s, out var t)) return t;
            }
            catch { }
            return null;
        }

        private static void Save(AppTheme theme)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
                key?.SetValue(RegistryValue, theme.ToString());
            }
            catch { }
        }
    }
}
