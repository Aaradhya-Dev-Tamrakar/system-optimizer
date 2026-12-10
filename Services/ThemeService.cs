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
    /// Palettes: warm Claude-style ivory (Light) and charcoal (Dark). Clay is the single interactive accent.
    /// </summary>
    public static class ThemeService
    {
        private const string RegistryPath = @"Software\WinGovernor";
        private const string RegistryValue = "Theme";

        public static AppTheme Current { get; private set; } = AppTheme.Dark;
        public static event Action<AppTheme>? ThemeChanged;

        private static readonly Dictionary<string, string> Dark = new()
        {
            ["BgDark"] = "#262624",
            ["BgSidebar"] = "#1F1E1D",
            ["BgCard"] = "#30302E",
            ["BgCardHover"] = "#393937",
            ["BgCardSubtle"] = "#2A2A28",
            ["BgSurface"] = "#393937",
            ["BgCardActive"] = "#3A2E29",
            ["BorderSubtle"] = "#34342F",
            ["BorderCard"] = "#3E3E38",
            ["BorderCardHover"] = "#4F4E47",
            ["BorderCardActive"] = "#65635A",
            ["AccentPrimary"] = "#E58F70",
            ["AccentPrimaryHover"] = "#EDA88E",
            ["AccentPrimaryDark"] = "#D97757",
            ["AccentFill"] = "#B5532F",
            ["AccentFillHover"] = "#9E4627",
            ["DangerFill"] = "#A8261E",
            ["AccentCyan"] = "#E58F70",
            ["AccentBlue"] = "#9DB4D1",
            ["AccentIndigo"] = "#8FA8C8",
            ["AccentPurple"] = "#8FA8C8",
            ["AccentGreen"] = "#6FBF7F",
            ["AccentYellow"] = "#E5BD5A",
            ["AccentOrange"] = "#EBA55C",
            ["AccentRed"] = "#F08A7D",
            ["BadgeBgPrimary"] = "#3A2B25",
            ["BadgeBorderPrimary"] = "#5C3F33",
            ["BadgeBgSuccess"] = "#26332A",
            ["BadgeBorderSuccess"] = "#3B5442",
            ["BadgeBgWarning"] = "#3A3222",
            ["BadgeBorderWarning"] = "#5E4F2E",
            ["BadgeBgDanger"] = "#3C2624",
            ["BadgeBorderDanger"] = "#62382F",
            ["BadgeBgInfo"] = "#2C3138",
            ["BadgeBorderInfo"] = "#434C58",
            ["BadgeBgDefault"] = "#30302E",
            ["BadgeBorderDefault"] = "#3E3E38",
            ["TextPrimary"] = "#FAF9F5",
            ["TextSecondary"] = "#C2C0B6",
            ["TextMuted"] = "#AAA8A0",
            ["TextDisabled"] = "#6E6C66",
            ["DangerHoverBg"] = "#4A2A26",
            ["ScrollThumb"] = "#4F4E47",
            ["ScrollThumbHover"] = "#65635A"
        };

        private static readonly Dictionary<string, string> Light = new()
        {
            ["BgDark"] = "#FAF9F5",
            ["BgSidebar"] = "#F0EEE6",
            ["BgCard"] = "#FFFFFF",
            ["BgCardHover"] = "#F5F3EC",
            ["BgCardSubtle"] = "#F7F6F1",
            ["BgSurface"] = "#FFFFFF",
            ["BgCardActive"] = "#F7E9E2",
            ["BorderSubtle"] = "#EEECE3",
            ["BorderCard"] = "#E8E6DC",
            ["BorderCardHover"] = "#D6D3C6",
            ["BorderCardActive"] = "#B8B4A6",
            ["AccentPrimary"] = "#9E4A2A",
            ["AccentPrimaryHover"] = "#924326",
            ["AccentPrimaryDark"] = "#7A381F",
            ["AccentFill"] = "#B5532F",
            ["AccentFillHover"] = "#9E4627",
            ["DangerFill"] = "#A8261E",
            ["AccentCyan"] = "#9E4A2A",
            ["AccentBlue"] = "#3A5A85",
            ["AccentIndigo"] = "#7F93B3",
            ["AccentPurple"] = "#7F93B3",
            ["AccentGreen"] = "#2F6B35",
            ["AccentYellow"] = "#7D5A0E",
            ["AccentOrange"] = "#8F4A12",
            ["AccentRed"] = "#A8261E",
            ["BadgeBgPrimary"] = "#F7E6DE",
            ["BadgeBorderPrimary"] = "#EBC3B1",
            ["BadgeBgSuccess"] = "#E4EFE2",
            ["BadgeBorderSuccess"] = "#B9D4B5",
            ["BadgeBgWarning"] = "#F6EDD8",
            ["BadgeBorderWarning"] = "#E3CE9C",
            ["BadgeBgDanger"] = "#F7E1DE",
            ["BadgeBorderDanger"] = "#E8B4AC",
            ["BadgeBgInfo"] = "#E6EBF1",
            ["BadgeBorderInfo"] = "#C3CEDD",
            ["BadgeBgDefault"] = "#F0EEE6",
            ["BadgeBorderDefault"] = "#E8E6DC",
            ["TextPrimary"] = "#141413",
            ["TextSecondary"] = "#3D3D3A",
            ["TextMuted"] = "#64635E",
            ["TextDisabled"] = "#9C9A92",
            ["DangerHoverBg"] = "#F1D0CA",
            ["ScrollThumb"] = "#D6D3C6",
            ["ScrollThumbHover"] = "#B8B4A6"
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
