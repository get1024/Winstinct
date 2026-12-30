using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Winstinct.Core.Updates;

/// <summary>One downloadable release asset attached to a GitHub release.</summary>
public sealed record UpdateAsset(
    string Name,
    string DownloadUrl,
    long SizeBytes,
    string? ContentType = null);

/// <summary>Parsed release metadata and architecture-matched assets for a Winstinct GitHub release.</summary>
public sealed record UpdateReleaseManifest(
    AppVersion Version,
    string TagName,
    string? Name,
    string? ReleaseNotes,
    string? HtmlUrl,
    DateTimeOffset? PublishedAtUtc,
    bool IsPreRelease,
    bool IsDraft,
    string ArchitectureRid,
    UpdateAsset? InstallerAsset,
    UpdateAsset? PortableAsset,
    UpdateAsset? ChecksumsAsset);

/// <summary>
/// Pure parser for GitHub Releases API JSON responses, selecting the matching Winstinct
/// installer (<c>Winstinct-*-{rid}-Setup.exe</c>), portable archive (<c>Winstinct-*-{rid}.zip</c>),
/// and <c>SHA256SUMS.txt</c> assets over HTTPS only.
/// </summary>
public static class GitHubReleaseParser
{
    public const string ChecksumsFileName = "SHA256SUMS.txt";

    /// <summary>Parses a GitHub release JSON payload for <paramref name="architectureRid"/> (e.g. <c>win-x64</c>, <c>win-arm64</c>).</summary>
    public static UpdateReleaseManifest Parse(string releaseJson, string architectureRid)
    {
        if (!TryParse(releaseJson, architectureRid, out var manifest, out var error) || manifest is null)
        {
            throw new FormatException(error ?? "Failed to parse GitHub release JSON.");
        }
        return manifest;
    }

    /// <summary>Attempts to parse a GitHub release JSON payload for <paramref name="architectureRid"/>.</summary>
    public static bool TryParse(
        string? releaseJson,
        string? architectureRid,
        out UpdateReleaseManifest? manifest,
        out string? error)
    {
        manifest = null;
        error = null;

        if (string.IsNullOrWhiteSpace(releaseJson))
        {
            error = "Release JSON cannot be empty.";
            return false;
        }

        if (!TryNormalizeRid(architectureRid, out var rid))
        {
            error = $"Unsupported architecture RID '{architectureRid}'. Expected 'win-x64' or 'win-arm64'.";
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(releaseJson, CoreJsonOptions.LenientDocument);
        }
        catch (JsonException ex)
        {
            error = $"Invalid GitHub release JSON: {ex.Message}";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "GitHub release JSON root must be an object.";
                return false;
            }

            var tagName = TryGetString(root, "tag_name")?.Trim();
            if (string.IsNullOrWhiteSpace(tagName))
            {
                error = "GitHub release JSON is missing 'tag_name'.";
                return false;
            }

            if (!AppVersion.TryParse(tagName, out var version) || version is null)
            {
                error = $"GitHub release tag '{tagName}' is not a valid SemVer 2.0 version.";
                return false;
            }

            var name = TryGetString(root, "name");
            var body = TryGetString(root, "body");
            var htmlUrl = TryGetString(root, "html_url");
            if (htmlUrl is not null && !IsHttpsUrl(htmlUrl))
            {
                htmlUrl = null;
            }

            DateTimeOffset? publishedAt = null;
            var publishedRaw = TryGetString(root, "published_at");
            if (!string.IsNullOrWhiteSpace(publishedRaw)
                && DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                publishedAt = dto.ToUniversalTime();
            }

            var isPreRelease = (TryGetBool(root, "prerelease") ?? false) || version.IsPreRelease;
            var isDraft = TryGetBool(root, "draft") ?? false;

            UpdateAsset? installer = null;
            UpdateAsset? portable = null;
            UpdateAsset? checksums = null;

            var installerSuffix = $"-{rid}-Setup.exe";
            var portableSuffix = $"-{rid}.zip";

            if (TryGetProperty(root, "assets", out var assetsElem) && assetsElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in assetsElem.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var assetName = TryGetString(item, "name")?.Trim();
                    var downloadUrl = TryGetString(item, "browser_download_url")?.Trim();
                    if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl)) continue;
                    if (!IsHttpsUrl(downloadUrl)) continue;

                    var size = TryGetLong(item, "size") ?? 0;
                    var contentType = TryGetString(item, "content_type");
                    var asset = new UpdateAsset(assetName, downloadUrl, size, contentType);

                    if (checksums is null && assetName.Equals(ChecksumsFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        checksums = asset;
                    }
                    else if (installer is null
                             && assetName.StartsWith("Winstinct-", StringComparison.OrdinalIgnoreCase)
                             && assetName.EndsWith(installerSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        installer = asset;
                    }
                    else if (portable is null
                             && assetName.StartsWith("Winstinct-", StringComparison.OrdinalIgnoreCase)
                             && assetName.EndsWith(portableSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        portable = asset;
                    }
                }
            }

            manifest = new UpdateReleaseManifest(
                Version: version,
                TagName: tagName,
                Name: name,
                ReleaseNotes: body,
                HtmlUrl: htmlUrl,
                PublishedAtUtc: publishedAt,
                IsPreRelease: isPreRelease,
                IsDraft: isDraft,
                ArchitectureRid: rid,
                InstallerAsset: installer,
                PortableAsset: portable,
                ChecksumsAsset: checksums);
            return true;
        }
    }

    private static bool TryNormalizeRid(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        switch (input.Trim().ToLowerInvariant())
        {
            case "win-x64":
            case "x64":
                normalized = "win-x64";
                return true;
            case "win-arm64":
            case "arm64":
                normalized = "win-arm64";
                return true;
            default:
                return false;
        }
    }

    private static bool IsHttpsUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(uri.Host);

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool? TryGetBool(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    private static long? TryGetLong(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val)
            ? val
            : null;
}

/// <summary>Parses GNU <c>SHA256SUMS.txt</c> manifests and performs constant-time SHA-256 stream verification.</summary>
public static class Sha256SumsParser
{
    private const int Sha256HexLength = 64;

    /// <summary>
    /// Looks up the expected 64-character lowercase SHA-256 hex digest for <paramref name="fileName"/>
    /// in a <c>SHA256SUMS.txt</c> document.
    /// </summary>
    public static bool TryFindHash(string? sumsContent, string? fileName, out string sha256Hex)
    {
        sha256Hex = string.Empty;
        if (string.IsNullOrWhiteSpace(sumsContent) || string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var targetName = NormalizeChecksumFileName(fileName);
        if (targetName.Length == 0) return false;

        using var reader = new StringReader(sumsContent);
        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            // Standard GNU sha256sum format: "<64-hex>  <filename>" or "<64-hex> *<filename>" or "<64-hex>\t<filename>".
            var splitIdx = line.IndexOfAny([' ', '\t']);
            if (splitIdx != Sha256HexLength) continue;

            var hashPart = line[..Sha256HexLength];
            if (!IsValidSha256Hex(hashPart)) continue;

            var namePart = line[splitIdx..].TrimStart(' ', '\t');
            if (namePart.StartsWith('*'))
            {
                namePart = namePart[1..];
            }
            var entryName = NormalizeChecksumFileName(namePart);
            if (entryName.Length == 0) continue;

            if (entryName.Equals(targetName, StringComparison.OrdinalIgnoreCase))
            {
                sha256Hex = hashPart.ToLowerInvariant();
                return true;
            }
        }

        return false;
    }

    /// <summary>Computes the SHA-256 digest of <paramref name="data"/> and compares it in constant time against <paramref name="expectedHex"/>.</summary>
    public static bool VerifySha256(Stream data, string? expectedHex)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (string.IsNullOrWhiteSpace(expectedHex)) return false;

        var trimmed = expectedHex.Trim();
        if (!IsValidSha256Hex(trimmed)) return false;

        var expectedBytes = Convert.FromHexString(trimmed);
        var actualBytes = SHA256.HashData(data);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    /// <summary>Computes the lowercase 64-character SHA-256 hex digest of <paramref name="data"/>.</summary>
    public static string ComputeSha256Hex(Stream data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    private static string NormalizeChecksumFileName(string raw)
    {
        var trimmed = raw.Trim();
        while (trimmed.StartsWith("./", StringComparison.Ordinal) || trimmed.StartsWith(@".\", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }
        return Path.GetFileName(trimmed.Replace('\\', '/'));
    }

    private static bool IsValidSha256Hex(string value)
    {
        if (value.Length != Sha256HexLength) return false;
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }
        return true;
    }
}

/// <summary>Clock-injected cadence evaluator for automatic background update checks (default: 12h normal, 2h retry on failure).</summary>
public sealed record UpdateSchedule
{
    public static readonly TimeSpan DefaultCadence = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultRetryCadence = TimeSpan.FromHours(2);

    public TimeSpan Cadence { get; }
    public TimeSpan RetryCadence { get; }

    public UpdateSchedule() : this(DefaultCadence, DefaultRetryCadence)
    {
    }

    public UpdateSchedule(TimeSpan cadence) : this(cadence, DefaultRetryCadence)
    {
    }

    public UpdateSchedule(TimeSpan cadence, TimeSpan retryCadence)
    {
        if (cadence <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cadence), "Update check cadence must be positive.");
        }
        if (retryCadence <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryCadence), "Update retry cadence must be positive.");
        }
        Cadence = cadence;
        RetryCadence = retryCadence;
    }

    /// <summary>Returns true when no check has occurred yet or at least <see cref="Cadence"/> has elapsed since <paramref name="lastChecked"/>.</summary>
    public bool IsCheckDue(DateTimeOffset? lastChecked, DateTimeOffset now) =>
        IsCheckDue(lastChecked, lastCheckSucceeded: true, now);

    /// <summary>
    /// Returns true when no check has occurred yet or the effective cadence (<see cref="Cadence"/> on success,
    /// <see cref="RetryCadence"/> after a failed/offline check) has elapsed since <paramref name="lastChecked"/>.
    /// </summary>
    public bool IsCheckDue(DateTimeOffset? lastChecked, bool lastCheckSucceeded, DateTimeOffset now)
    {
        if (lastChecked is null) return true;
        var effectiveCadence = lastCheckSucceeded ? Cadence : RetryCadence;
        return now - lastChecked.Value >= effectiveCadence;
    }

    /// <summary>
    /// Computes how long to wait before the next automatic check. Clamps future clock skew to one
    /// effective interval so a forward-shifted timestamp never parks the background loop indefinitely.
    /// </summary>
    public TimeSpan TimeUntilNextCheck(DateTimeOffset? lastChecked, bool lastCheckSucceeded, DateTimeOffset now)
    {
        var effectiveCadence = lastCheckSucceeded ? Cadence : RetryCadence;
        if (lastChecked is null) return TimeSpan.Zero;
        var age = now - lastChecked.Value;
        if (age < TimeSpan.Zero) return effectiveCadence;
        var remaining = effectiveCadence - age;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>Returns the next scheduled check timestamp after <paramref name="lastChecked"/>, or null if due immediately.</summary>
    public DateTimeOffset? NextCheckAt(DateTimeOffset? lastChecked, bool lastCheckSucceeded = true) =>
        lastChecked?.Add(lastCheckSucceeded ? Cadence : RetryCadence);
}
