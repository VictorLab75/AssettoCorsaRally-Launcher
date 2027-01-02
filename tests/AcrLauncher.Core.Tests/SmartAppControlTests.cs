using AcrLauncher.Setup;

namespace AcrLauncher.Core.Tests;

/// <summary>The setup's message when Windows' Smart App Control is on (GitHub issue 8).</summary>
public class SmartAppControlTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(2, false)] // evaluating: blocks nothing
    [InlineData(null, false)] // Windows 10
    [InlineData("1", false)]
    public void OnlyWhenOn(object? state, bool on) => Assert.Equal(on, SmartAppControl.IsOn(state));

    [Fact]
    public void EveryLanguageSaysItAll()
    {
        Assert.Equal(10, SmartAppControl.Languages.Count());
        var seen = new HashSet<string>();
        foreach (var id in SmartAppControl.Languages)
            foreach (var text in new[] { SmartAppControl.Before("ACR Launcher", id), SmartAppControl.Blocked("ACR Launcher", id) })
            {
                Assert.True(seen.Add(text));
                Assert.Contains("ACR Launcher", text);
                Assert.DoesNotContain("{", text);
                Assert.Contains("Windows", text);
                Assert.DoesNotContain("\n\n\n", text);
            }
    }

    [Theory]
    [InlineData(0x0407, 0x07)] // German, Germany
    [InlineData(0x0C07, 0x07)] // German, Austria
    [InlineData(0x0816, 0x16)] // Portuguese, Portugal
    [InlineData(0x0409, 0)] // English
    [InlineData(0x0413, 0)] // Dutch: not one of the launcher's languages
    public void WindowsLanguage(int windows, int used) =>
        Assert.Equal(SmartAppControl.Before("ACR Launcher", used), SmartAppControl.Before("ACR Launcher", windows));
}
