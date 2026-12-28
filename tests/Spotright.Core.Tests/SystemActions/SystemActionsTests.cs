using Spotright.Core.Search;
using Spotright.Core.SystemActions;

namespace Spotright.Core.Tests.SystemActions;

public class SystemActionsTests
{
    [Fact]
    public void CatalogContainsExactlyAll32SystemActionsAcrossFourCategories()
    {
        var allIds = Enum.GetValues<SystemActionId>();
        Assert.Equal(32, allIds.Length);
        Assert.Equal(32, SystemActionCatalog.All.Count);

        Assert.Equal(7, SystemActionCatalog.ByCategory(SystemActionCategory.Power).Count);
        Assert.Equal(3, SystemActionCatalog.ByCategory(SystemActionCategory.Media).Count);
        Assert.Equal(9, SystemActionCatalog.ByCategory(SystemActionCategory.Audio).Count);
        Assert.Equal(13, SystemActionCatalog.ByCategory(SystemActionCategory.Shell).Count);

        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in allIds)
        {
            var info = SystemActionCatalog.Get(id);
            Assert.Equal(id, info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Slug));
            Assert.True(slugs.Add(info.Slug), $"Duplicate slug '{info.Slug}'.");
            Assert.False(string.IsNullOrWhiteSpace(info.Name));
            Assert.False(string.IsNullOrWhiteSpace(info.ChineseName));
            Assert.False(string.IsNullOrWhiteSpace(info.Glyph));
            Assert.NotEmpty(info.Keywords);
            Assert.NotEmpty(info.ChineseKeywords);
            Assert.False(info.Profile.Title.IsEmpty);
            Assert.Equal($"sysaction:{info.Slug}", info.EntryId);
        }
    }

    [Fact]
    public void DestructiveActionsRequireConfirmationAndSafeActionsDoNot()
    {
        SystemActionId[] expectedDestructive =
        [
            SystemActionId.Restart,
            SystemActionId.ShutDown,
            SystemActionId.LogOut,
            SystemActionId.EmptyRecycleBin,
            SystemActionId.QuitAllApps,
        ];

        foreach (var info in SystemActionCatalog.All)
        {
            var shouldConfirm = expectedDestructive.Contains(info.Id);
            Assert.Equal(shouldConfirm, info.RequiresConfirmation);
        }
    }

    [Fact]
    public void FindBySlugHandlesKebabCasePrefixEnumNamesAndMissingValues()
    {
        Assert.Equal(SystemActionId.LockScreen, SystemActionCatalog.FindBySlug("lock-screen")?.Id);
        Assert.Equal(SystemActionId.ToggleDarkMode, SystemActionCatalog.FindBySlug("  TOGGLE-DARK-MODE  ")?.Id);
        Assert.Equal(SystemActionId.EmptyRecycleBin, SystemActionCatalog.FindBySlug("sysaction:empty-recycle-bin")?.Id);
        Assert.Equal(SystemActionId.SleepDisplays, SystemActionCatalog.FindBySlug("SleepDisplays")?.Id);

        Assert.Null(SystemActionCatalog.FindBySlug(null));
        Assert.Null(SystemActionCatalog.FindBySlug(""));
        Assert.Null(SystemActionCatalog.FindBySlug("non-existent-action"));
    }

    [Fact]
    public void PresetVolumeHelperReturnsExactScalarsForVolumePresetsOnly()
    {
        Assert.True(SystemActionCatalog.TryGetPresetVolume(SystemActionId.Volume0, out var v0));
        Assert.Equal(0.0, v0);
        Assert.True(SystemActionCatalog.TryGetPresetVolume(SystemActionId.Volume25, out var v25));
        Assert.Equal(0.25, v25);
        Assert.True(SystemActionCatalog.TryGetPresetVolume(SystemActionId.Volume50, out var v50));
        Assert.Equal(0.50, v50);
        Assert.True(SystemActionCatalog.TryGetPresetVolume(SystemActionId.Volume75, out var v75));
        Assert.Equal(0.75, v75);
        Assert.True(SystemActionCatalog.TryGetPresetVolume(SystemActionId.Volume100, out var v100));
        Assert.Equal(1.0, v100);

        Assert.False(SystemActionCatalog.TryGetPresetVolume(SystemActionId.VolumeUp, out _));
        Assert.False(SystemActionCatalog.TryGetPresetVolume(SystemActionId.ToggleMute, out _));
    }

    [Fact]
    public void SearchSupportsEnglishChineseAndPinyinQueries()
    {
        var lockHits = SystemActionCatalog.Search("lock screen");
        Assert.NotEmpty(lockHits);
        Assert.Equal(SystemActionId.LockScreen, lockHits[0].Id);

        var darkHits = SystemActionCatalog.Search("dark mode");
        Assert.Contains(darkHits, a => a.Id == SystemActionId.ToggleDarkMode);

        var zhShutdown = SystemActionCatalog.Search("关机");
        Assert.NotEmpty(zhShutdown);
        Assert.Equal(SystemActionId.ShutDown, zhShutdown[0].Id);

        var zhBluetooth = SystemActionCatalog.Search("切换蓝牙");
        Assert.NotEmpty(zhBluetooth);
        Assert.Equal(SystemActionId.ToggleBluetooth, zhBluetooth[0].Id);

        var pinyinLock = SystemActionCatalog.Search("suoping");
        Assert.Contains(pinyinLock, a => a.Id == SystemActionId.LockScreen);

        var pinyinShutdown = SystemActionCatalog.Search("guanji");
        Assert.Contains(pinyinShutdown, a => a.Id == SystemActionId.ShutDown);

        Assert.Equal(5, SystemActionCatalog.Search("", limit: 5).Count);
        Assert.Empty(SystemActionCatalog.Search("lock", limit: 0));
    }

    [Fact]
    public void VolumeLevelClampAndPercentConversionsHandleBoundariesAndNonFiniteValues()
    {
        Assert.Equal(0.0, VolumeLevel.Clamp(-0.5));
        Assert.Equal(1.0, VolumeLevel.Clamp(1.8));
        Assert.Equal(0.0, VolumeLevel.Clamp(double.NaN));
        Assert.Equal(0.0, VolumeLevel.Clamp(double.NegativeInfinity));
        Assert.Equal(1.0, VolumeLevel.Clamp(double.PositiveInfinity));
        Assert.Equal(0.42, VolumeLevel.Clamp(0.42));

        Assert.Equal(0, VolumeLevel.ToPercent(-1));
        Assert.Equal(0, VolumeLevel.ToPercent(0.0));
        Assert.Equal(35, VolumeLevel.ToPercent(0.35));
        Assert.Equal(100, VolumeLevel.ToPercent(1.5));

        Assert.Equal(0.0, VolumeLevel.FromPercent(-10));
        Assert.Equal(0.55, VolumeLevel.FromPercent(55));
        Assert.Equal(1.0, VolumeLevel.FromPercent(120));

        Assert.Equal(0.15, VolumeLevel.Snap(0.14));
        Assert.Equal(0.10, VolumeLevel.Snap(0.12));
    }

    [Fact]
    public void VolumeLevelStepUpAndStepDownWalkCleanFivePercentGrid()
    {
        var level = 0.0;
        for (var expectedPercent = 5; expectedPercent <= 100; expectedPercent += 5)
        {
            level = VolumeLevel.StepUp(level);
            Assert.Equal(expectedPercent, VolumeLevel.ToPercent(level));
        }

        // Clamps cleanly at 100%.
        Assert.Equal(1.0, VolumeLevel.StepUp(1.0));
        Assert.Equal(1.0, VolumeLevel.StepUp(1.5));

        for (var expectedPercent = 95; expectedPercent >= 0; expectedPercent -= 5)
        {
            level = VolumeLevel.StepDown(level);
            Assert.Equal(expectedPercent, VolumeLevel.ToPercent(level));
        }

        // Clamps cleanly at 0%.
        Assert.Equal(0.0, VolumeLevel.StepDown(0.0));
        Assert.Equal(0.0, VolumeLevel.StepDown(-0.3));
    }

    [Fact]
    public void VolumeLevelHandlesOffGridValuesAndFloatingPointDrift()
    {
        // Off-grid values snap to the next/previous 5% mark.
        Assert.Equal(0.15, VolumeLevel.StepUp(0.12));
        Assert.Equal(0.10, VolumeLevel.StepDown(0.12));
        Assert.Equal(0.05, VolumeLevel.StepUp(0.01));
        Assert.Equal(0.00, VolumeLevel.StepDown(0.01));
        Assert.Equal(1.00, VolumeLevel.StepUp(0.99));
        Assert.Equal(0.95, VolumeLevel.StepDown(0.99));

        // Values within floating-point epsilon of a grid line must never get stuck on the same step.
        Assert.Equal(0.20, VolumeLevel.StepUp(0.14999999999999999));
        Assert.Equal(0.35, VolumeLevel.StepUp(0.30000000000000004));
        Assert.Equal(0.10, VolumeLevel.StepDown(0.15000000000000002));
        Assert.Equal(0.25, VolumeLevel.StepDown(0.29999999999999999));
    }
}
