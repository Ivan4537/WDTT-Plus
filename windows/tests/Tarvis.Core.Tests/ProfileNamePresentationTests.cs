using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ProfileNamePresentationTests
{
    [Theory]
    [InlineData("🇩🇪 Германия", "Германия", "de")]
    [InlineData("🇫🇮 | Финляндия", "Финляндия", "fi")]
    [InlineData("🇨🇿", "CZ", "cz")]
    [InlineData("Свой сервер", "Свой сервер", null)]
    [InlineData("🔒 Мой сервер", "🔒 Мой сервер", null)]
    [InlineData("", "", null)]
    public void WindowsLabelsSeparateFlagFromTextWithoutChangingSavedNames(string name, string text, string? code)
    {
        var label = ProfileNamePresentation.Parse(name);
        Assert.Equal(text, label.Text); Assert.Equal(code, label.CountryCode);
        var profile = new Profile { Name = name };
        _ = profile.DisplayName;
        Assert.Equal(name, profile.Name);
    }
}
