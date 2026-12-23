using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using LabelOnce.Core;
using Wpf.Ui.Appearance;

namespace LabelOnce.Desktop.Services;

public static class ThemeService
{
    static ResourceDictionary? palette;
    public static string Mode { get; private set; } = "system";
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    public static void Apply(string? mode)
    {
        Mode = ThemePreference.Normalize(mode);
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        IsDark = Mode == "dark" || Mode == "system" && Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 1)) == 0;
        bool highContrast = SystemParameters.HighContrast;
        ApplicationThemeManager.Apply(highContrast ? ApplicationTheme.HighContrast : IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light);
        var resources = Application.Current.Resources;
        if (palette is not null) resources.MergedDictionaries.Remove(palette);
        palette = new ResourceDictionary { Source = new Uri($"pack://application:,,,/LabelOnce;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml") };
        if (highContrast)
        {
            foreach (var name in new[] { "Bg0", "Bg1", "Bg2", "Bg3", "Card", "Button", "ButtonPressed", "DisabledBg", "CanvasBg", "IslandBg", "HeroChip", "HeroGradient" })
                palette[name] = SystemColors.WindowBrush;
            foreach (var name in new[] { "TextPrimary", "TextSecondary", "Warning", "ChartLoss", "HeroText" })
                palette[name] = SystemColors.WindowTextBrush;
            foreach (var name in new[] { "Stroke", "Line", "ControlBorder", "IslandBorder", "HeroBorder" }) palette[name] = SystemColors.ActiveBorderBrush;
            foreach (var name in new[] { "Accent", "AccentHover", "AccentPressed", "Selection", "ButtonHover", "Danger", "DangerHover", "DangerPressed" })
                palette[name] = SystemColors.HighlightBrush;
            foreach (var name in new[] { "OnAccent", "OnDanger" }) palette[name] = SystemColors.HighlightTextBrush;
            palette["DisabledText"] = SystemColors.GrayTextBrush;
        }
        resources.MergedDictionaries.Add(palette);
        Changed?.Invoke();
    }

    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
}
