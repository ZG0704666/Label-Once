using Xunit;
namespace LabelOnce.Core.Tests;
public sealed class ThemePreferenceTests
{
    [Theory]
    [InlineData(null, "system")]
    [InlineData("", "system")]
    [InlineData("unknown", "system")]
    [InlineData("light", "light")]
    [InlineData("dark", "dark")]
    [InlineData("system", "system")]
    public void OlderOrUnknownPreferencesFollowSystem(string? value,string expected) => Assert.Equal(expected,ThemePreference.Normalize(value));
}
