namespace LabelOnce.Core;

public static class ThemePreference
{
    public static string Normalize(string? value) => value is "light" or "dark" ? value : "system";
}
