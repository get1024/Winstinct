using Winstinct.Core.Updates;
using Winstinct.Services;

namespace Winstinct.Desktop.Tests.Services;

public sealed class SecretVaultTests
{
    [Fact]
    public void FailedUpdateAndMigrationPreserveUnreadableVaultAndPermitRetry()
    {
        var root = Directory.CreateTempSubdirectory("WinstinctVaultTests-");
        try
        {
            var legacy = root.CreateSubdirectory("legacy").FullName;
            var current = root.CreateSubdirectory("current").FullName;
            var target = Path.Combine(current, "secrets.dpapi");
            Assert.True(SecretVault.TrySet(Path.Combine(legacy, "secrets.dpapi"), "sample", "test"));
            byte[] unreadable = [1, 2, 3];
            File.WriteAllBytes(target, unreadable);
            Assert.False(SecretVault.TrySet(target, "other", "test"));
            var result = LegacyDataMigrator.MigrateIfNeeded(legacy, current, SecretVault.MergeFromLegacyFile);
            Assert.Equal(LegacyMigrationStatus.PartialWithWarnings, result.Status);
            Assert.Equal(unreadable, File.ReadAllBytes(target));

            File.Delete(target);
            Assert.True(SecretVault.TrySet(target, "other", "test"));
            var retry = LegacyDataMigrator.MigrateIfNeeded(legacy, current, SecretVault.MergeFromLegacyFile);
            Assert.Contains("secrets.dpapi", retry.MigratedItems);
        }
        finally { root.Delete(recursive: true); }
    }
}
