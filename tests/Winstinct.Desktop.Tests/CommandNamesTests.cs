using Winstinct.Launcher;

namespace Winstinct.Desktop.Tests;

public sealed class CommandNamesTests
{
    [Fact]
    public void EveryCommandNameRoundTripsInBothChannels()
    {
        foreach (var expected in Enum.GetValues<CommandId>())
        {
            Assert.True(CommandNames.TryHotKey($"command:{expected}", out var hotKey));
            Assert.True(CommandNames.TryDeepLink(expected.ToString().ToLowerInvariant(), out var link));
            Assert.Equal(expected, hotKey);
            Assert.Equal(expected, link);
        }
    }

    [Fact]
    public void CompatibilityAliasesStayInTheirOriginalChannels()
    {
        Assert.True(CommandNames.TryHotKey(" COMMAND:Support Spotright ", out var legacy));
        Assert.Equal(CommandId.SupportWinstinct, legacy);
        Assert.True(CommandNames.TryDeepLink("window-switcher", out var window));
        Assert.Equal(CommandId.SwitchWindows, window);
        Assert.False(CommandNames.TryHotKey("window-switcher", out _));
        Assert.False(CommandNames.TryDeepLink("command:Quit", out _));
        Assert.False(CommandNames.TryDeepLink("symbols", out _));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("99999")]
    [InlineData("Settings,Quit")]
    [InlineData("")]
    public void CommandsRequireASingleName(string text)
    {
        Assert.False(CommandNames.TryHotKey(text, out _));
        Assert.False(CommandNames.TryDeepLink(text, out _));
    }
}
