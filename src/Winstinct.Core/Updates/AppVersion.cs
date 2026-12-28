using System.Globalization;

namespace Winstinct.Core.Updates;

/// <summary>
/// Full Semantic Versioning 2.0.0 implementation (<c>MAJOR.MINOR.PATCH[-prerelease][+build]</c>)
/// with optional leading <c>v</c> tag prefix support and exact SemVer 2.0 precedence ordering.
/// </summary>
public sealed class AppVersion : IComparable<AppVersion>, IComparable, IEquatable<AppVersion>
{
    private readonly string[] _preReleaseParts;

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? PreRelease { get; }
    public string? BuildMetadata { get; }

    /// <summary>True when this version carries a SemVer 2.0 pre-release identifier (e.g. <c>-beta.1</c>).</summary>
    public bool IsPreRelease => PreRelease is not null;

    public AppVersion(int major, int minor, int patch, string? preRelease = null, string? buildMetadata = null)
    {
        if (major < 0) throw new ArgumentOutOfRangeException(nameof(major), "Major version cannot be negative.");
        if (minor < 0) throw new ArgumentOutOfRangeException(nameof(minor), "Minor version cannot be negative.");
        if (patch < 0) throw new ArgumentOutOfRangeException(nameof(patch), "Patch version cannot be negative.");

        if (preRelease is not null)
        {
            if (!TryValidatePreRelease(preRelease, out _preReleaseParts))
            {
                throw new FormatException($"Invalid SemVer 2.0 pre-release identifier '{preRelease}'.");
            }
        }
        else
        {
            _preReleaseParts = [];
        }

        if (buildMetadata is not null && !IsValidBuildMetadata(buildMetadata))
        {
            throw new FormatException($"Invalid SemVer 2.0 build metadata '{buildMetadata}'.");
        }

        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease;
        BuildMetadata = buildMetadata;
    }

    private AppVersion(int major, int minor, int patch, string? preRelease, string[] preReleaseParts, string? buildMetadata)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease;
        _preReleaseParts = preReleaseParts;
        BuildMetadata = buildMetadata;
    }

    /// <summary>Parses a SemVer 2.0 string (with optional leading <c>v</c>/<c>V</c>) or throws <see cref="FormatException"/>.</summary>
    public static AppVersion Parse(string input)
    {
        if (!TryParse(input, out var version) || version is null)
        {
            throw new FormatException($"Invalid SemVer 2.0 version string '{input}'.");
        }
        return version;
    }

    /// <summary>Attempts to parse a SemVer 2.0 string (accepting an optional leading <c>v</c> or <c>V</c>).</summary>
    public static bool TryParse(string? input, out AppVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var span = input.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
        {
            span = span[1..];
        }
        if (span.IsEmpty) return false;

        string? buildMetadata = null;
        var plusIdx = span.IndexOf('+');
        if (plusIdx >= 0)
        {
            var buildSpan = span[(plusIdx + 1)..];
            var buildStr = buildSpan.ToString();
            if (!IsValidBuildMetadata(buildStr)) return false;
            buildMetadata = buildStr;
            span = span[..plusIdx];
        }

        string? preRelease = null;
        string[] preReleaseParts = [];
        var dashIdx = span.IndexOf('-');
        if (dashIdx >= 0)
        {
            var preSpan = span[(dashIdx + 1)..];
            var preStr = preSpan.ToString();
            if (!TryValidatePreRelease(preStr, out preReleaseParts)) return false;
            preRelease = preStr;
            span = span[..dashIdx];
        }

        // Core version: strictly MAJOR.MINOR.PATCH with no leading zeros.
        var dot1 = span.IndexOf('.');
        if (dot1 <= 0) return false;
        var rest1 = span[(dot1 + 1)..];
        var dot2 = rest1.IndexOf('.');
        if (dot2 <= 0) return false;
        var majorSpan = span[..dot1];
        var minorSpan = rest1[..dot2];
        var patchSpan = rest1[(dot2 + 1)..];
        if (patchSpan.IndexOf('.') >= 0) return false;

        if (!TryParseNumericIdentifier(majorSpan, out var major)
            || !TryParseNumericIdentifier(minorSpan, out var minor)
            || !TryParseNumericIdentifier(patchSpan, out var patch))
        {
            return false;
        }

        version = new AppVersion(major, minor, patch, preRelease, preReleaseParts, buildMetadata);
        return true;
    }

    /// <summary>
    /// Compares two versions strictly by SemVer 2.0 §11 precedence rules.
    /// Pre-release versions sort before their corresponding normal release (<c>1.2.0-beta.1 &lt; 1.2.0</c>),
    /// and <see cref="BuildMetadata"/> is ignored for precedence.
    /// </summary>
    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        if (ReferenceEquals(this, other)) return 0;

        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        var thisPre = _preReleaseParts.Length > 0;
        var otherPre = other._preReleaseParts.Length > 0;
        if (!thisPre && !otherPre) return 0;
        if (thisPre && !otherPre) return -1;
        if (!thisPre && otherPre) return 1;

        var minLen = Math.Min(_preReleaseParts.Length, other._preReleaseParts.Length);
        for (var i = 0; i < minLen; i++)
        {
            var left = _preReleaseParts[i];
            var right = other._preReleaseParts[i];
            if (string.Equals(left, right, StringComparison.Ordinal)) continue;

            var leftNumeric = IsAllAsciiDigits(left);
            var rightNumeric = IsAllAsciiDigits(right);

            if (leftNumeric && rightNumeric)
            {
                // Valid SemVer numeric identifiers have no leading zeros, so length then ordinal matches exact numeric value for arbitrary width.
                cmp = left.Length.CompareTo(right.Length);
                return cmp != 0 ? cmp : string.CompareOrdinal(left, right);
            }

            // Per SemVer 2.0 §11.4.3: numeric identifiers always have lower precedence than non-numeric identifiers.
            if (leftNumeric) return -1;
            if (rightNumeric) return 1;

            return string.CompareOrdinal(left, right);
        }

        return _preReleaseParts.Length.CompareTo(other._preReleaseParts.Length);
    }

    int IComparable.CompareTo(object? obj) => obj switch
    {
        null => 1,
        AppVersion other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type {nameof(AppVersion)}.", nameof(obj)),
    };

    /// <summary>Precedence equality per SemVer 2.0 (ignores <see cref="BuildMetadata"/>, consistent with <see cref="CompareTo"/>).</summary>
    public bool Equals(AppVersion? other) =>
        other is not null
        && Major == other.Major
        && Minor == other.Minor
        && Patch == other.Patch
        && string.Equals(PreRelease, other.PreRelease, StringComparison.Ordinal);

    /// <summary>Exact equality including <see cref="BuildMetadata"/>.</summary>
    public bool EqualsExact(AppVersion? other) =>
        Equals(other) && string.Equals(BuildMetadata, other?.BuildMetadata, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is AppVersion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);

    public override string ToString()
    {
        var core = string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
        if (PreRelease is null && BuildMetadata is null) return core;
        if (PreRelease is not null && BuildMetadata is not null) return $"{core}-{PreRelease}+{BuildMetadata}";
        return PreRelease is not null ? $"{core}-{PreRelease}" : $"{core}+{BuildMetadata}";
    }

    public static bool operator ==(AppVersion? left, AppVersion? right) => EqualityComparer<AppVersion>.Default.Equals(left, right);
    public static bool operator !=(AppVersion? left, AppVersion? right) => !(left == right);
    public static bool operator <(AppVersion? left, AppVersion? right) => left is null ? right is not null : left.CompareTo(right) < 0;
    public static bool operator <=(AppVersion? left, AppVersion? right) => left is null || left.CompareTo(right) <= 0;
    public static bool operator >(AppVersion? left, AppVersion? right) => left is not null && left.CompareTo(right) > 0;
    public static bool operator >=(AppVersion? left, AppVersion? right) => left is null ? right is null : left.CompareTo(right) >= 0;

    private static bool TryParseNumericIdentifier(ReadOnlySpan<char> span, out int value)
    {
        value = 0;
        if (span.IsEmpty) return false;
        if (span.Length > 1 && span[0] == '0') return false;
        foreach (var c in span)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryValidatePreRelease(string preRelease, out string[] parts)
    {
        parts = [];
        if (preRelease.Length == 0) return false;

        var split = preRelease.Split('.');
        foreach (var part in split)
        {
            if (part.Length == 0 || !IsValidIdentifierChars(part)) return false;
            if (IsAllAsciiDigits(part) && part.Length > 1 && part[0] == '0') return false;
        }

        parts = split;
        return true;
    }

    private static bool IsValidBuildMetadata(string buildMetadata)
    {
        if (buildMetadata.Length == 0) return false;
        foreach (var part in buildMetadata.Split('.'))
        {
            if (part.Length == 0 || !IsValidIdentifierChars(part)) return false;
        }
        return true;
    }

    private static bool IsValidIdentifierChars(string identifier)
    {
        foreach (var c in identifier)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
        }
        return true;
    }

    private static bool IsAllAsciiDigits(string identifier)
    {
        if (identifier.Length == 0) return false;
        foreach (var c in identifier)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return true;
    }
}
