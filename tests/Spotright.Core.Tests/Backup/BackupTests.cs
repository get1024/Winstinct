using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Spotright.Core.Backup;
using Spotright.Core.Quicklinks;
using Spotright.Core.Snippets;

namespace Spotright.Core.Tests.Backup;

public class BackupTests : IDisposable
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public BackupTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"spotright-backup-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void SpotrightArchiveRoundTripPreservesAllCategoriesAndExcludesSensitiveData()
    {
        var sourceDir = Path.Combine(_tempRoot, "source");
        var destDir = Path.Combine(_tempRoot, "dest");
        var archivePath = Path.Combine(_tempRoot, "backup.spotright");

        SeedFullDataDirectory(sourceDir);

        var manifest = BackupArchiveCodec.ExportToFile(
            sourceDir,
            archivePath,
            BackupCategory.All,
            appVersion: "1.2.0",
            createdAtUtc: FixedTime,
            machineName: "WORKSTATION-TEST");

        Assert.Equal(BackupManifest.CurrentFormatVersion, manifest.FormatVersion);
        Assert.Equal("1.2.0", manifest.AppVersion);
        Assert.Equal(FixedTime, manifest.CreatedAtUtc);
        Assert.Equal("WORKSTATION-TEST", manifest.MachineName);
        Assert.Equal(BackupCategory.All, manifest.IncludedCategories);
        Assert.True(manifest.ExcludedDisclosures.Count >= 3);
        Assert.Contains(manifest.ExcludedDisclosures, d => d.Contains("clipboard", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(manifest.ExcludedDisclosures, d => d.Contains("consent", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(manifest.ExcludedDisclosures, d => d.Contains("token", StringComparison.OrdinalIgnoreCase));

        // Verify sensitive files were NEVER written into the ZIP archive.
        using (var zip = ZipFile.OpenRead(archivePath))
        {
            var entryNames = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("manifest.json", entryNames);
            Assert.DoesNotContain(entryNames, n => n.Contains("clipboard", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.Contains("tokens.json", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.Contains("hooks-consent", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.Contains(".tmp", StringComparison.OrdinalIgnoreCase));
        }

        // Inspect archive returns matching manifest.
        var inspected = BackupArchiveCodec.InspectArchive(archivePath);
        Assert.Equal(manifest.FormatVersion, inspected.FormatVersion);
        Assert.Equal(manifest.AppVersion, inspected.AppVersion);
        Assert.Equal(manifest.IncludedCategories, inspected.IncludedCategories);
        Assert.Equal(manifest.MachineName, inspected.MachineName);

        // Full restore round-trip.
        var summary = BackupArchiveCodec.ImportFromFile(archivePath, destDir, BackupCategory.All);
        Assert.Equal(12, summary.FilesRestored); // 8 single JSON files + 2 snippets + 2 notes
        Assert.Equal(0, summary.FilesSkipped);
        Assert.Empty(summary.Warnings);

        Assert.Equal("{\"hotkey\":\"Alt+Space\"}", File.ReadAllText(Path.Combine(destDir, "settings.json")));
        Assert.Equal("{\"app:code\":{}}", File.ReadAllText(Path.Combine(destDir, "launcher-ranking.json")));
        Assert.Equal("[\"app:code\"]", File.ReadAllText(Path.Combine(destDir, "favorites.json")));
        Assert.Equal("{\"aliases\":{}}", File.ReadAllText(Path.Combine(destDir, "launcher-customization.json")));
        Assert.Equal("{\"quicklinks\":[]}", File.ReadAllText(Path.Combine(destDir, "quicklinks.json")));
        Assert.Equal("{\"layouts\":[]}", File.ReadAllText(Path.Combine(destDir, "window-layouts.json")));
        Assert.Equal("{\"commands\":[]}", File.ReadAllText(Path.Combine(destDir, "custom-commands.json")));
        Assert.Equal("{\"pinned\":[]}", File.ReadAllText(Path.Combine(destDir, "emoji-usage.json")));
        Assert.Equal("# Greeting\nHello!", File.ReadAllText(Path.Combine(destDir, "snippets", "greeting.md")));
        Assert.Equal("# Sub\nNested snippet", File.ReadAllText(Path.Combine(destDir, "snippets", "team", "sub.md")));
        Assert.Equal("# Todo\n- [ ] Ship Wave 2", File.ReadAllText(Path.Combine(destDir, "notes", "todo.md")));
        Assert.Equal("# Ideas\nLiquid Glass", File.ReadAllText(Path.Combine(destDir, "notes", "ideas.md")));
        Assert.False(File.Exists(Path.Combine(destDir, "clipboard.db")));
    }

    [Fact]
    public void SelectiveCategoryRestoreRestoresOnlyChosenCategories()
    {
        var sourceDir = Path.Combine(_tempRoot, "sel-src");
        var destDir = Path.Combine(_tempRoot, "sel-dst");
        var archivePath = Path.Combine(_tempRoot, "selective.spotright");

        SeedFullDataDirectory(sourceDir);
        BackupArchiveCodec.ExportToFile(sourceDir, archivePath, BackupCategory.All, "1.2.0", FixedTime, "HOST");

        var summary = BackupArchiveCodec.ImportFromFile(
            archivePath,
            destDir,
            BackupCategory.Settings | BackupCategory.Notes);

        Assert.Equal(3, summary.FilesRestored); // settings.json + 2 notes
        Assert.Equal(9, summary.FilesSkipped);
        Assert.Empty(summary.Warnings);

        Assert.True(File.Exists(Path.Combine(destDir, "settings.json")));
        Assert.True(File.Exists(Path.Combine(destDir, "notes", "todo.md")));
        Assert.False(File.Exists(Path.Combine(destDir, "quicklinks.json")));
        Assert.False(Directory.Exists(Path.Combine(destDir, "snippets")));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("data/../../evil.txt")]
    [InlineData("data/snippets/../../../outside.md")]
    [InlineData(@"C:\Windows\System32\evil.dll")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:relative.txt")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\Windows\win.ini")]
    [InlineData(@"\\server\share\evil.txt")]
    [InlineData(@"data\..\..\escape.txt")]
    [InlineData(@"data\settings.json")]
    [InlineData("data/settings.json:hiddenStream")]
    [InlineData("data/bad\0name.json")]
    public void ZipSlipAndMaliciousEntryPathsAreRejectedBeforeWritingAnything(string maliciousEntryPath)
    {
        var zipPath = Path.Combine(_tempRoot, $"malicious-{Guid.NewGuid():N}.spotright");
        var destDir = Path.Combine(_tempRoot, $"dst-{Guid.NewGuid():N}");

        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "manifest.json", ValidManifestJson());
            // Put a legitimate entry BEFORE the malicious entry to verify two-phase atomicity.
            WriteZipText(zip, "data/settings.json", "{\"hotkey\":\"Alt+Space\"}");
            WriteZipText(zip, maliciousEntryPath, "pwned");
        }

        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.InspectArchive(zipPath));
        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.ImportFromFile(zipPath, destDir, BackupCategory.All));
        Assert.False(Directory.Exists(destDir));
    }

    [Fact]
    public void SymlinkExternalAttributesAreRejectedOnBothUnixAndWindows()
    {
        var unixSymlinkZip = Path.Combine(_tempRoot, "unix-symlink.spotright");
        using (var fs = File.Create(unixSymlinkZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "manifest.json", ValidManifestJson());
            var entry = zip.CreateEntry("data/settings.json");
            entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16)); // POSIX S_IFLNK | 0777
            using var writer = new StreamWriter(entry.Open());
            writer.Write("/etc/shadow");
        }

        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.InspectArchive(unixSymlinkZip));

        var winReparseZip = Path.Combine(_tempRoot, "win-reparse.spotright");
        using (var fs = File.Create(winReparseZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "manifest.json", ValidManifestJson());
            var entry = zip.CreateEntry("data/settings.json");
            entry.ExternalAttributes = (int)FileAttributes.ReparsePoint;
            using var writer = new StreamWriter(entry.Open());
            writer.Write("junction");
        }

        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.InspectArchive(winReparseZip));
    }

    [Fact]
    public void SizeLimitsRejectOversizedEntryTotalSizeAndEntryCount()
    {
        var limits = new BackupArchiveLimits(
            MaxEntryUncompressedBytes: 1024,
            MaxTotalUncompressedBytes: 2048,
            MaxEntryCount: 4,
            MaxManifestBytes: 1024);

        // 1. Single entry over limit
        var oversizedEntryZip = Path.Combine(_tempRoot, "big-entry.spotright");
        using (var fs = File.Create(oversizedEntryZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "manifest.json", ValidManifestJson());
            WriteZipText(zip, "data/settings.json", new string('A', 1500));
        }
        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.InspectArchive(oversizedEntryZip, limits));

        // 2. Total uncompressed size over limit across multiple legal-sized entries
        var oversizedTotalZip = Path.Combine(_tempRoot, "big-total.spotright");
        using (var fs = File.Create(oversizedTotalZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "manifest.json", ValidManifestJson());
            WriteZipText(zip, "data/settings.json", new string('A', 900));
            WriteZipText(zip, "data/quicklinks.json", new string('B', 900));
            WriteZipText(zip, "data/favorites.json", new string('C', 900));
        }
        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.InspectArchive(oversizedTotalZip, limits));

        // 3. Entry count over limit
        var tooManyEntriesZip = Path.Combine(_tempRoot, "many-entries.spotright");
        using (var fs = File.Create(tooManyEntriesZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "manifest.json", ValidManifestJson());
            for (var i = 0; i < 5; i++)
            {
                WriteZipText(zip, $"data/notes/n{i}.md", "hi");
            }
        }
        Assert.Throws<BackupSecurityException>(() => BackupArchiveCodec.InspectArchive(tooManyEntriesZip, limits));
    }

    [Theory]
    [InlineData("", "", 16, 1, 1, "77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442fcd0069ded0948f8326a753a0fc81f17e8d3e0fb2e0d3628cf35e20c38d18906")]
    [InlineData("password", "NaCl", 1024, 8, 16, "fdbabe1c9d3472007856e7190d01e9fe7c6ad7cbc8237830e77376634b3731622eaf30d92e22a3886ff109279d9830dac727afb94a83ee6d8360cbdfa2cc0640")]
    [InlineData("pleaseletmein", "SodiumChloride", 16384, 8, 1, "7023bdcb3afd7348461c06cd81fd38ebfda8fbba904f8e3ea9b543f6545da1f2d5432955613f0fcf62d49705242a9af9e61e85dc0d651e40dfcf017b45575887")]
    public void ScryptKdfMatchesRfc7914OfficialTestVectors(
        string password,
        string salt,
        int n,
        int r,
        int p,
        string expectedHex)
    {
        var derived = ScryptKdf.DeriveKey(
            Encoding.UTF8.GetBytes(password),
            Encoding.UTF8.GetBytes(salt),
            n,
            r,
            p,
            derivedKeyLength: 64);

        Assert.Equal(expectedHex, Convert.ToHexStringLower(derived));
    }

    [Fact]
    public void PureAes256GcmMatchesDotNetAesGcmAndSupports16ByteIv()
    {
        var key = Convert.FromHexString("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
        var nonce12 = Convert.FromHexString("aabbccddeeff001122334455");
        var plaintext = Encoding.UTF8.GetBytes("Spotright AES-256-GCM verification payload across multiple 16-byte blocks!");
        var aad = Encoding.UTF8.GetBytes("header-aad");

        var expectedCipher = new byte[plaintext.Length];
        var expectedTag = new byte[16];
        using (var native = new AesGcm(key, 16))
        {
            native.Encrypt(nonce12, plaintext, expectedCipher, expectedTag, aad);
        }

        var pureCipher = new byte[plaintext.Length];
        var pureTag = new byte[16];
        RaycastImporter.Aes256GcmPureEncrypt(key, nonce12, plaintext, pureCipher, pureTag, aad);

        Assert.Equal(expectedCipher, pureCipher);
        Assert.Equal(expectedTag, pureTag);

        var decrypted12 = new byte[plaintext.Length];
        RaycastImporter.Aes256GcmPureDecrypt(key, nonce12, pureCipher, pureTag, decrypted12, aad);
        Assert.Equal(plaintext, decrypted12);

        // Also test 16-byte IV (used in RAYCFG3 .rayconfig files) and tamper detection.
        var iv16 = Convert.FromHexString("0102030405060708090a0b0c0d0e0f10");
        var cipher16 = new byte[plaintext.Length];
        var tag16 = new byte[16];
        RaycastImporter.Aes256GcmEncrypt(key, iv16, plaintext, cipher16, tag16);

        var plain16 = new byte[plaintext.Length];
        RaycastImporter.Aes256GcmDecrypt(key, iv16, cipher16, tag16, plain16);
        Assert.Equal(plaintext, plain16);

        // Tamper 1 bit of ciphertext -> must fail authentication.
        cipher16[5] ^= 0x01;
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            RaycastImporter.Aes256GcmDecrypt(key, iv16, cipher16, tag16, new byte[plaintext.Length]));
    }

    [Fact]
    public void RaycastImporterParsesPlainJsonWithoutMutatingStores()
    {
        const string json = """
        {
          "quicklinks": {
            "quicklinks": [
              {
                "name": "GitHub Issues",
                "link": "https://github.com/get1024/Spotright/issues?q={Query=is:open}",
                "keyword": "ghi",
                "openWith": "com.apple.Safari"
              },
              {
                "name": "GitHub Issues",
                "link": "https://github.com/get1024/Spotright/issues?q={Query=is:open}"
              },
              {
                "name": "Missing Link"
              }
            ]
          },
          "snippets": [
            {
              "title": "Email Signoff",
              "text": "Best regards,\nSpotright Team",
              "keyword": ";sig",
              "tags": ["work", "email"]
            },
            {
              "title": "Empty Content",
              "text": ""
            }
          ]
        }
        """;

        var qlStore = new QuicklinkStore();
        var snStore = new SnippetStore(Path.Combine(_tempRoot, "snippets-untouched"));

        var result = RaycastImporter.ImportFromJson(json, FixedTime);

        Assert.Single(result.Quicklinks);
        Assert.Equal("GitHub Issues", result.Quicklinks[0].Name);
        Assert.Equal(
            "https://github.com/get1024/Spotright/issues?q={argument name=\"Query\" default=\"is:open\"}",
            result.Quicklinks[0].Link);
        Assert.Equal("ghi", result.Quicklinks[0].Keyword);
        Assert.Null(result.Quicklinks[0].OpenWith); // macOS bundle ID cleared with warning

        Assert.Single(result.Snippets);
        Assert.Equal("Email Signoff", result.Snippets[0].Name);
        Assert.Equal("Best regards,\nSpotright Team", result.Snippets[0].Content);
        Assert.Equal(";sig", result.Snippets[0].Keyword);
        Assert.True(result.Snippets[0].AutoExpand);
        Assert.Equal(["work", "email"], result.Snippets[0].Tags);

        Assert.True(result.Warnings.Count >= 4); // duplicate quicklink, missing link, macOS openWith, empty snippet
        // Confirm stores remain completely untouched until explicit user confirmation.
        Assert.Empty(qlStore.All);
        Assert.Empty(snStore.LoadAll());
    }

    [Theory]
    [InlineData(RayconfigKdfKind.Scrypt, 16)]
    [InlineData(RayconfigKdfKind.Pbkdf2Sha256, 12)]
    public void RaycastImporterDecryptsEncryptedRayconfigArchivesAndRejectsWrongPassword(RayconfigKdfKind kdf, int ivLength)
    {
        const string payloadJson = """
        {
          "quicklinks": [
            { "name": "Spotright Docs", "link": "https://github.com/get1024/Spotright/search?q={query}", "keyword": "sr" }
          ],
          "snippets": [
            { "name": "Daily Standup", "text": "Yesterday:\nToday:\nBlockers:", "keyword": "!standup" }
          ]
        }
        """;

        var archiveBytes = RaycastImporter.CreateEncryptedRayconfig(
            payloadJson,
            password: "correct-horse-battery-staple",
            kdf: kdf,
            scryptCostN: 1024,
            pbkdf2Iterations: 10_000,
            ivLength: ivLength);

        var filePath = Path.Combine(_tempRoot, $"export-{kdf}.rayconfig");
        File.WriteAllBytes(filePath, archiveBytes);

        var imported = RaycastImporter.ImportFromFile(filePath, "correct-horse-battery-staple", FixedTime);
        Assert.Single(imported.Quicklinks);
        Assert.Equal("Spotright Docs", imported.Quicklinks[0].Name);
        Assert.Single(imported.Snippets);
        Assert.Equal("Daily Standup", imported.Snippets[0].Name);
        Assert.Empty(imported.Warnings);

        // Wrong password and missing password must fail with cryptographic authentication errors.
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            RaycastImporter.ImportFromFile(filePath, "wrong-password", FixedTime));
        Assert.Throws<CryptographicException>(() =>
            RaycastImporter.ImportFromFile(filePath, password: null, FixedTime));

        // Tampered archive byte fails authentication.
        var tampered = archiveBytes.ToArray();
        tampered[^1] ^= 0xFF;
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            RaycastImporter.ImportFromBytes(tampered, "correct-horse-battery-staple", FixedTime));
    }

    [Fact]
    public void ExportToStreamAndImportFromStreamRoundTripCleanly()
    {
        var sourceDir = Path.Combine(_tempRoot, "stream-src");
        var destDir = Path.Combine(_tempRoot, "stream-dst");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllText(Path.Combine(sourceDir, "settings.json"), "{\"themeMode\":\"dark\"}");
        File.WriteAllText(Path.Combine(sourceDir, "quicklinks.json"), "{\"version\":1,\"quicklinks\":[]}");

        using var ms = new MemoryStream();
        var exported = BackupArchiveCodec.ExportToStream(
            sourceDir,
            ms,
            BackupCategory.Settings | BackupCategory.Quicklinks,
            "1.2.0",
            FixedTime,
            "STREAM-HOST");

        Assert.Equal(BackupCategory.Settings | BackupCategory.Quicklinks, exported.IncludedCategories);

        ms.Position = 0;
        var inspected = BackupArchiveCodec.InspectStream(ms);
        Assert.Equal("STREAM-HOST", inspected.MachineName);

        ms.Position = 0;
        var restored = BackupArchiveCodec.ImportFromStream(ms, destDir, BackupCategory.Settings | BackupCategory.Quicklinks);
        Assert.Equal(2, restored.FilesRestored);
        Assert.Equal("{\"themeMode\":\"dark\"}", File.ReadAllText(Path.Combine(destDir, "settings.json")));
        Assert.Equal("{\"version\":1,\"quicklinks\":[]}", File.ReadAllText(Path.Combine(destDir, "quicklinks.json")));
    }

    private static void SeedFullDataDirectory(string dir)
    {
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "snippets", "team"));
        Directory.CreateDirectory(Path.Combine(dir, "notes"));
        Directory.CreateDirectory(Path.Combine(dir, "clipboard-images"));

        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"hotkey\":\"Alt+Space\"}");
        File.WriteAllText(Path.Combine(dir, "launcher-ranking.json"), "{\"app:code\":{}}");
        File.WriteAllText(Path.Combine(dir, "favorites.json"), "[\"app:code\"]");
        File.WriteAllText(Path.Combine(dir, "launcher-customization.json"), "{\"aliases\":{}}");
        File.WriteAllText(Path.Combine(dir, "quicklinks.json"), "{\"quicklinks\":[]}");
        File.WriteAllText(Path.Combine(dir, "window-layouts.json"), "{\"layouts\":[]}");
        File.WriteAllText(Path.Combine(dir, "custom-commands.json"), "{\"commands\":[]}");
        File.WriteAllText(Path.Combine(dir, "emoji-usage.json"), "{\"pinned\":[]}");
        File.WriteAllText(Path.Combine(dir, "snippets", "greeting.md"), "# Greeting\nHello!");
        File.WriteAllText(Path.Combine(dir, "snippets", "team", "sub.md"), "# Sub\nNested snippet");
        File.WriteAllText(Path.Combine(dir, "snippets", "draft.md.tmp"), "ignore temp");
        File.WriteAllText(Path.Combine(dir, "notes", "todo.md"), "# Todo\n- [ ] Ship Wave 2");
        File.WriteAllText(Path.Combine(dir, "notes", "ideas.md"), "# Ideas\nLiquid Glass");

        // Security-excluded sensitive files that must NEVER appear in backups.
        File.WriteAllText(Path.Combine(dir, "clipboard.db"), "SQLite sensitive clipboard history");
        File.WriteAllText(Path.Combine(dir, "clipboard-images", "secret.png"), "PNG");
        File.WriteAllText(Path.Combine(dir, "tokens.json"), "{\"apiKey\":\"sk-secret\"}");
        File.WriteAllText(Path.Combine(dir, "hooks-consent.json"), "{\"granted\":true}");
    }

    private static string ValidManifestJson() => """
    {
      "formatVersion": 1,
      "appVersion": "1.2.0",
      "createdAtUtc": "2026-12-28T12:00:00Z",
      "machineName": "TEST-PC",
      "includedCategories": "All",
      "excludedDisclosures": ["Clipboard SQLite history excluded."]
    }
    """;

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
