using Winstinct.Core.MenuSearch;
using Winstinct.Core.Search;

namespace Winstinct.Core.Tests.MenuSearch;

public class MenuSearchTests
{
    private static IReadOnlyList<MenuTreeNode> SampleMenuBar() =>
    [
        new MenuTreeNode("&File", Children:
        [
            new MenuTreeNode("&New Window\tCtrl+Shift+N", RuntimeToken: "tok-new"),
            new MenuTreeNode("&Save\tCtrl+S", RuntimeToken: "tok-save"),
            new MenuTreeNode("Save &As...", Shortcut: "Ctrl+Shift+S", RuntimeToken: "tok-save-as"),
            new MenuTreeNode("-", IsSeparator: true),
            new MenuTreeNode("E&xport", Children:
            [
                new MenuTreeNode("&PDF", Shortcut: "Ctrl+E", RuntimeToken: "tok-pdf"),
                new MenuTreeNode("Markdown", RuntimeToken: "tok-md"),
                new MenuTreeNode("Legacy Format", IsEnabled: false, RuntimeToken: "tok-legacy"),
            ]),
            new MenuTreeNode("Save && E&xit", RuntimeToken: "tok-save-exit"),
        ]),
        new MenuTreeNode("&Edit", Children:
        [
            new MenuTreeNode("&Undo", Shortcut: "Ctrl+Z", RuntimeToken: "tok-undo"),
            new MenuTreeNode("&Find in Files", Shortcut: "Ctrl+Shift+F", RuntimeToken: "tok-find"),
            new MenuTreeNode("Disabled Submenu", IsEnabled: false, Children:
            [
                new MenuTreeNode("Hidden Child", IsEnabled: true, RuntimeToken: "tok-hidden"),
            ]),
        ]),
    ];

    [Fact]
    public void FlattenNormalizesMnemonicsShortcutsSeparatorsAndFullPaths()
    {
        var items = MenuSearchEngine.Flatten(SampleMenuBar());

        // Excludes separators, container submenus, and disabled items/descendants by default.
        Assert.Equal(8, items.Count);

        var pdf = Assert.Single(items, i => i.Title == "PDF");
        Assert.Equal(["File", "Export", "PDF"], pdf.Path);
        Assert.Equal("File \u2192 Export \u2192 PDF", pdf.FullPath);
        Assert.Equal("File \u2192 Export", pdf.ParentPath);
        Assert.Equal("Ctrl+E", pdf.Shortcut);
        Assert.True(pdf.IsEnabled);
        Assert.Equal("tok-pdf", pdf.RuntimeToken);

        var save = Assert.Single(items, i => i.Title == "Save");
        Assert.Equal("Ctrl+S", save.Shortcut);

        var saveAndExit = Assert.Single(items, i => i.Title == "Save & Exit");
        Assert.Equal("File \u2192 Save & Exit", saveAndExit.FullPath);

        // Including disabled returns both disabled leaf and child of disabled submenu (marked disabled).
        var withDisabled = MenuSearchEngine.Flatten(SampleMenuBar(), includeDisabled: true);
        Assert.Equal(10, withDisabled.Count);
        var hiddenChild = Assert.Single(withDisabled, i => i.Title == "Hidden Child");
        Assert.False(hiddenChild.IsEnabled);
    }

    [Fact]
    public void FullPathHandlesBothFullPathAndAncestorOnlyConstruction()
    {
        var withFullPath = new MenuItemRecord("1", "PDF", ["File", "Export", "PDF"], "Ctrl+E", true, null);
        var withAncestorsOnly = new MenuItemRecord("2", "PDF", ["File", "Export"], "Ctrl+E", true, null);
        var rootItem = new MenuItemRecord("3", "Quit", [], "Alt+F4", true, null);

        Assert.Equal("File \u2192 Export \u2192 PDF", withFullPath.FullPath);
        Assert.Equal("File \u2192 Export", withFullPath.ParentPath);

        Assert.Equal("File \u2192 Export \u2192 PDF", withAncestorsOnly.FullPath);
        Assert.Equal("File \u2192 Export", withAncestorsOnly.ParentPath);

        Assert.Equal("Quit", rootItem.FullPath);
        Assert.Equal(string.Empty, rootItem.ParentPath);
    }

    [Fact]
    public void DeduplicatePrefersEnabledAndShortcutBearingItems()
    {
        var records = new[]
        {
            new MenuItemRecord("a", "PDF", ["File", "Export", "PDF"], null, IsEnabled: false, RuntimeToken: null),
            new MenuItemRecord("b", "PDF", ["File", "Export", "PDF"], null, IsEnabled: true, RuntimeToken: null),
            new MenuItemRecord("c", "pdf", ["file", "export", "pdf"], "Ctrl+E", IsEnabled: true, RuntimeToken: "live"),
            new MenuItemRecord("d", "Undo", ["Edit", "Undo"], "Ctrl+Z", IsEnabled: true, RuntimeToken: "u1"),
        };

        var deduped = MenuSearchEngine.Deduplicate(records);
        Assert.Equal(2, deduped.Count);
        Assert.Equal("c", deduped[0].Id);
        Assert.Equal("Ctrl+E", deduped[0].Shortcut);
        Assert.Equal("live", deduped[0].RuntimeToken);
        Assert.Equal("d", deduped[1].Id);
    }

    [Fact]
    public void FlattenGuardsAgainstCyclicMenuTrees()
    {
        var children = new List<MenuTreeNode>();
        var root = new MenuTreeNode("Root", Children: children);
        children.Add(root);
        children.Add(new MenuTreeNode("Safe Leaf", RuntimeToken: "ok"));

        var items = MenuSearchEngine.Flatten([root]);
        var leaf = Assert.Single(items);
        Assert.Equal("Safe Leaf", leaf.Title);
    }

    [Fact]
    public void IsAppExcludedNormalizesPathsExtensionsAndCase()
    {
        Assert.True(MenuSearchEngine.IsAppExcluded("1Password"));
        Assert.True(MenuSearchEngine.IsAppExcluded(@"C:\Program Files\1Password\1password.exe"));
        Assert.True(MenuSearchEngine.IsAppExcluded("KeePassXC.exe"));
        Assert.True(MenuSearchEngine.IsAppExcluded("winstinct.exe"));
        Assert.False(MenuSearchEngine.IsAppExcluded("notepad.exe"));
        Assert.False(MenuSearchEngine.IsAppExcluded(null));
        Assert.False(MenuSearchEngine.IsAppExcluded("   "));

        string[] customExcluded = ["SecretApp.exe", "VaultTool"];
        Assert.True(MenuSearchEngine.IsAppExcluded(@"D:\Tools\SecretApp.exe", customExcluded));
        Assert.True(MenuSearchEngine.IsAppExcluded("vaulttool", customExcluded));
        Assert.False(MenuSearchEngine.IsAppExcluded("1Password", customExcluded));
    }

    [Fact]
    public void SearchRanksBothLeafTitlesAndBreadcrumbPathsIncludingBilingualMenus()
    {
        var items = MenuSearchEngine.Flatten(SampleMenuBar());

        // Exact leaf title hit ranks #1.
        var leafHits = MenuSearchEngine.Search(items, "PDF");
        Assert.NotEmpty(leafHits);
        Assert.Equal("File \u2192 Export \u2192 PDF", leafHits[0].FullPath);

        // Breadcrumb query combining submenu and leaf finds the item.
        var breadcrumbHits = MenuSearchEngine.Search(items, "export pdf");
        Assert.NotEmpty(breadcrumbHits);
        Assert.Equal("File \u2192 Export \u2192 PDF", breadcrumbHits[0].FullPath);

        var rootAndLeaf = MenuSearchEngine.Search(items, "file pdf");
        Assert.Contains(rootAndLeaf, i => i.FullPath == "File \u2192 Export \u2192 PDF");

        // Chinese & Pinyin menu tree search.
        var zhMenu = new[]
        {
            new MenuTreeNode("文件", Children:
            [
                new MenuTreeNode("导出", Children:
                [
                    new MenuTreeNode("PDF 文档", Shortcut: "Ctrl+E"),
                ]),
            ]),
        };
        var zhHits = MenuSearchEngine.Search(zhMenu, "导出");
        Assert.Single(zhHits);
        Assert.Equal("文件 \u2192 导出 \u2192 PDF 文档", zhHits[0].FullPath);

        var pinyinHits = MenuSearchEngine.Search(zhMenu, "daochu pdf");
        Assert.Single(pinyinHits);

        // Empty query returns enabled items up to limit.
        Assert.Equal(3, MenuSearchEngine.Search(items, "", limit: 3).Count);
        Assert.Empty(MenuSearchEngine.Search(items, "pdf", limit: 0));

        // Disabled filtering during Search.
        var allItems = MenuSearchEngine.Flatten(SampleMenuBar(), includeDisabled: true);
        Assert.Empty(MenuSearchEngine.Search(allItems, "Legacy Format", includeDisabled: false));
        Assert.Single(MenuSearchEngine.Search(allItems, "Legacy Format", includeDisabled: true));

        // Shortcut keyword matching.
        var byShortcut = MenuSearchEngine.Search(items, "Ctrl+Shift+F");
        Assert.Contains(byShortcut, i => i.Title == "Find in Files");
    }
}
