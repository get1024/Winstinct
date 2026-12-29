using Winstinct.Features.Settings;

namespace Winstinct.Desktop.Tests;

public sealed class SettingsPaneTests
{
    [Fact]
    public void EverySidebarTabHasExactlyOnePane()
    {
        var catalog = SettingsCatalog.AllTabs.Select(tab => tab.Id).Order(StringComparer.Ordinal);
        Assert.Equal(catalog, SettingsPaneBuilder.TabIds.Order(StringComparer.Ordinal));
    }
}
