using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Winstinct.Core.Calendar;

/// <summary>Supported video-conferencing and meeting providers recognized by Winstinct.</summary>
public enum MeetingProvider
{
    Zoom,
    MicrosoftTeams,
    GoogleMeet,
    Webex,
    SlackHuddle,
    Discord,
    FaceTime,
    Whereby,
    Jitsi,
    TencentMeeting,
    Feishu,
    DingTalk,
    Other,
}

/// <summary>A meeting link extracted from calendar event metadata, with optional native desktop protocol URI.</summary>
public sealed record MeetingLinkMatch(
    MeetingProvider Provider,
    string Url,
    string DisplayName,
    string? NativeLaunchUri);

/// <summary>
/// Pure meeting link extractor that scans calendar fields (Location, URL, Description/HTML)
/// and produces provider metadata plus native protocol handoff URIs where supported.
/// </summary>
public static partial class MeetingLinkExtractor
{
    [GeneratedRegex(@"<(script|style)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptStyleBlockRegex();

    [GeneratedRegex(@"<(?:br\s*/?|/?(?:p|div|li|tr|h[1-6]|section|article|blockquote)\b[^>]*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlBreakTagRegex();

    [GeneratedRegex(@"<!--[\s\S]*?-->|<(?!(?:https?|zoommtg|zoomus|msteams|slack|discord|facetime|facetime-audio|wemeet|feishu|lark|dingtalk|webex|wbx|mailto):)(?:[!/\?]?[a-zA-Z][^>]*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"href\s*=\s*(?:""([^""]+)""|'([^']+)')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlHrefRegex();

    [GeneratedRegex(
        @"(?:https?|zoommtg|zoomus|msteams|slack|discord|facetime|facetime-audio|wemeet|feishu|lark|dingtalk|webex|wbx):[^\s<>""'`\u3000]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CandidateUriRegex();

    [GeneratedRegex(@"[ \t\f\v]+", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalWhitespaceRegex();

    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex ExcessiveNewlinesRegex();

    [GeneratedRegex(@"^/(?:j|s|wc/join)/([0-9][0-9\- ]{4,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZoomMeetingIdPathRegex();

    [GeneratedRegex(@"^/huddle/([^/\s]+)/([^/\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlackHuddlePathRegex();

    [GeneratedRegex(@"^/p/([0-9]{6,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TencentNumericPathRegex();

    [GeneratedRegex(@"^/j/([0-9]{6,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumericJoinPathRegex();

    [GeneratedRegex(@"^/j/([A-Za-z0-9_\-]{4,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlphanumericJoinPathRegex();

    /// <summary>
    /// Strips HTML markup and decodes HTML entities cleanly into readable plain text,
    /// inserting breaks for block/line-break tags so adjacent URLs remain separated.
    /// </summary>
    public static string StripHtml(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var text = ScriptStyleBlockRegex().Replace(input, " ");
        text = HtmlBreakTagRegex().Replace(text, "\n");
        text = HtmlTagRegex().Replace(text, string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace('\u00A0', ' ');

        var lines = text.Split('\n');
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var cleaned = HorizontalWhitespaceRegex().Replace(lines[i], " ").Trim();
            if (cleaned.Length == 0)
            {
                if (sb.Length > 0 && sb[^1] != '\n')
                {
                    sb.Append('\n');
                }
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }
            sb.Append(cleaned);
        }

        return ExcessiveNewlinesRegex().Replace(sb.ToString(), "\n\n").Trim();
    }

    /// <summary>
    /// Scans the provided fields (typically Location, URL, and Description) and returns the highest-priority
    /// meeting link found, preferring known conferencing providers over generic links.
    /// </summary>
    public static MeetingLinkMatch? Extract(params string?[] fields)
    {
        if (fields is null || fields.Length == 0)
        {
            return null;
        }

        MeetingLinkMatch? fallbackOther = null;
        foreach (var match in ExtractAll(fields))
        {
            if (match.Provider != MeetingProvider.Other)
            {
                return match;
            }

            fallbackOther ??= match;
        }

        return fallbackOther;
    }

    /// <summary>
    /// Extracts all distinct meeting links across the provided fields in discovery order.
    /// </summary>
    public static IReadOnlyList<MeetingLinkMatch> ExtractAll(params string?[] fields)
    {
        if (fields is null || fields.Length == 0)
        {
            return [];
        }

        var results = new List<MeetingLinkMatch>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field))
            {
                continue;
            }

            // 1. Inspect HTML href attributes first so <a href="https://zoom.us/j/...">Join</a> is preserved.
            if (field.Contains('<', StringComparison.Ordinal))
            {
                foreach (Match hrefMatch in HtmlHrefRegex().Matches(field))
                {
                    var rawHref = hrefMatch.Groups[1].Success ? hrefMatch.Groups[1].Value : hrefMatch.Groups[2].Value;
                    var decodedHref = WebUtility.HtmlDecode(rawHref).Trim();
                    TryCollectCandidate(decodedHref, seenUrls, results);
                }
            }

            // 2. Strip HTML tags cleanly and scan plain-text URI candidates.
            var plain = field.Contains('<', StringComparison.Ordinal) || field.Contains('&', StringComparison.Ordinal)
                ? StripHtml(field)
                : field;

            foreach (Match uriMatch in CandidateUriRegex().Matches(plain))
            {
                TryCollectCandidate(uriMatch.Value, seenUrls, results);
            }
        }

        return results;
    }

    /// <summary>Classifies a single URL/URI into a <see cref="MeetingLinkMatch"/>, or <see langword="null"/> if not a meeting link.</summary>
    public static MeetingLinkMatch? TryClassify(string? rawCandidate)
    {
        if (string.IsNullOrWhiteSpace(rawCandidate))
        {
            return null;
        }

        var candidate = TrimTrailingPunctuation(rawCandidate.Trim());
        if (candidate.Length == 0)
        {
            return null;
        }

        candidate = UnwrapRedirectUrl(candidate);
        candidate = TrimTrailingPunctuation(candidate);

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https"))
        {
            return ClassifyNativeScheme(scheme, candidate);
        }

        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;

        // 1. Zoom
        if (IsZoomHost(host) && IsZoomMeetingPath(path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Zoom,
                candidate,
                "Zoom",
                BuildZoomNativeUri(uri));
        }

        // 2. Microsoft Teams
        if (IsTeamsHost(host) && IsTeamsMeetingPath(path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.MicrosoftTeams,
                candidate,
                "Microsoft Teams",
                BuildTeamsNativeUri(uri));
        }

        // 3. Google Meet
        if (IsGoogleMeet(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.GoogleMeet,
                candidate,
                "Google Meet",
                NativeLaunchUri: null);
        }

        // 4. Webex
        if (IsWebexHost(host) && IsWebexMeetingPath(path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Webex,
                candidate,
                "Webex",
                NativeLaunchUri: null);
        }

        // 5. Slack Huddle
        if (IsSlackHost(host) && IsSlackHuddlePath(path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.SlackHuddle,
                candidate,
                "Slack Huddle",
                BuildSlackNativeUri(path));
        }

        // 6. Discord
        if (IsDiscordMeeting(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Discord,
                candidate,
                "Discord",
                BuildDiscordNativeUri(path));
        }

        // 7. FaceTime
        if (host == "facetime.apple.com" && (path.StartsWith("/join", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(uri.Fragment)))
        {
            return new MeetingLinkMatch(
                MeetingProvider.FaceTime,
                candidate,
                "FaceTime",
                NativeLaunchUri: null);
        }

        // 8. Whereby
        if (IsWherebyMeeting(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Whereby,
                candidate,
                "Whereby",
                NativeLaunchUri: null);
        }

        // 9. Jitsi
        if (IsJitsiMeeting(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Jitsi,
                candidate,
                "Jitsi Meet",
                NativeLaunchUri: null);
        }

        // 10. Tencent Meeting / VooV Meeting
        if (IsTencentMeeting(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.TencentMeeting,
                candidate,
                "Tencent Meeting",
                BuildTencentNativeUri(uri));
        }

        // 11. Feishu / Lark
        if (IsFeishuMeeting(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Feishu,
                candidate,
                host.EndsWith("larksuite.com", StringComparison.Ordinal) ? "Lark" : "Feishu",
                BuildFeishuNativeUri(host, path));
        }

        // 12. DingTalk
        if (IsDingTalkMeeting(host, path))
        {
            return new MeetingLinkMatch(
                MeetingProvider.DingTalk,
                candidate,
                "DingTalk",
                BuildDingTalkNativeUri(path));
        }

        // 13. Other known conferencing providers or generic meet.* links
        if (TryClassifyOtherMeeting(host, path, out var otherDisplayName))
        {
            return new MeetingLinkMatch(
                MeetingProvider.Other,
                candidate,
                otherDisplayName,
                NativeLaunchUri: null);
        }

        return null;
    }

    private static void TryCollectCandidate(
        string rawCandidate,
        HashSet<string> seenUrls,
        List<MeetingLinkMatch> results)
    {
        var match = TryClassify(rawCandidate);
        if (match is not null && seenUrls.Add(match.Url))
        {
            results.Add(match);
        }
    }

    private static MeetingLinkMatch? ClassifyNativeScheme(string scheme, string candidate) => scheme switch
    {
        "zoommtg" or "zoomus" => new MeetingLinkMatch(MeetingProvider.Zoom, candidate, "Zoom", candidate),
        "msteams" => new MeetingLinkMatch(MeetingProvider.MicrosoftTeams, candidate, "Microsoft Teams", candidate),
        "slack" when candidate.Contains("huddle", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("call", StringComparison.OrdinalIgnoreCase) =>
            new MeetingLinkMatch(MeetingProvider.SlackHuddle, candidate, "Slack Huddle", candidate),
        "discord" => new MeetingLinkMatch(MeetingProvider.Discord, candidate, "Discord", candidate),
        "facetime" or "facetime-audio" => new MeetingLinkMatch(MeetingProvider.FaceTime, candidate, "FaceTime", candidate),
        "wemeet" => new MeetingLinkMatch(MeetingProvider.TencentMeeting, candidate, "Tencent Meeting", candidate),
        "feishu" => new MeetingLinkMatch(MeetingProvider.Feishu, candidate, "Feishu", candidate),
        "lark" => new MeetingLinkMatch(MeetingProvider.Feishu, candidate, "Lark", candidate),
        "dingtalk" => new MeetingLinkMatch(MeetingProvider.DingTalk, candidate, "DingTalk", candidate),
        "webex" or "wbx" => new MeetingLinkMatch(MeetingProvider.Webex, candidate, "Webex", candidate),
        _ => null,
    };

    private static string UnwrapRedirectUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.EndsWith(".safelinks.protection.outlook.com", StringComparison.Ordinal))
        {
            var inner = GetQueryParam(uri.Query, "url");
            if (!string.IsNullOrWhiteSpace(inner))
            {
                return inner;
            }
        }
        else if (host is "www.google.com" or "google.com" && uri.AbsolutePath.Equals("/url", StringComparison.OrdinalIgnoreCase))
        {
            var inner = GetQueryParam(uri.Query, "q") ?? GetQueryParam(uri.Query, "url");
            if (!string.IsNullOrWhiteSpace(inner))
            {
                return inner;
            }
        }

        return url;
    }

    private static string TrimTrailingPunctuation(string url)
    {
        var end = url.Length;
        while (end > 0)
        {
            var ch = url[end - 1];
            if (ch is '.' or ',' or ';' or ':' or '!' or '>' or ']' or '}' or '"' or '\'' or '\u201D' or '\u2019' or '\u3002' or '\uFF0C' or '\uFF09')
            {
                end--;
                continue;
            }

            if (ch == ')')
            {
                var opens = 0;
                var closes = 0;
                for (var i = 0; i < end; i++)
                {
                    if (url[i] == '(') opens++;
                    else if (url[i] == ')') closes++;
                }

                if (closes > opens)
                {
                    end--;
                    continue;
                }
            }

            break;
        }

        return url[..end];
    }

    private static bool IsDomainOrSubdomain(string host, string rootDomain) =>
        host.Equals(rootDomain, StringComparison.Ordinal)
        || host.EndsWith("." + rootDomain, StringComparison.Ordinal);

    private static bool HasNonRootPath(string path) =>
        !string.IsNullOrEmpty(path) && path.Length > 1 && path != "/";

    private static bool IsZoomHost(string host) =>
        IsDomainOrSubdomain(host, "zoom.us")
        || IsDomainOrSubdomain(host, "zoom.com")
        || IsDomainOrSubdomain(host, "zoom.com.cn")
        || IsDomainOrSubdomain(host, "zoomgov.com");

    private static bool IsZoomMeetingPath(string path) =>
        path.StartsWith("/j/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/s/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/w/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/wc/join/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/my/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/meeting/", StringComparison.OrdinalIgnoreCase);

    private static string? BuildZoomNativeUri(Uri uri)
    {
        var match = ZoomMeetingIdPathRegex().Match(uri.AbsolutePath);
        if (!match.Success)
        {
            return null;
        }

        var digits = new string(match.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 5)
        {
            return null;
        }

        var host = uri.Host.EndsWith("zoomgov.com", StringComparison.OrdinalIgnoreCase)
            ? "zoomgov.com"
            : "zoom.us";

        var pwd = GetQueryParam(uri.Query, "pwd");
        return string.IsNullOrEmpty(pwd)
            ? $"zoommtg://{host}/join?action=join&confno={digits}"
            : $"zoommtg://{host}/join?action=join&confno={digits}&pwd={Uri.EscapeDataString(pwd)}";
    }

    private static bool IsTeamsHost(string host) =>
        host is "teams.microsoft.com" or "teams.live.com" or "teams.microsoft.us" or "gov.teams.microsoft.us";

    private static bool IsTeamsMeetingPath(string path) =>
        path.StartsWith("/l/meetup-join", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/meet/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/dl/launcher/", StringComparison.OrdinalIgnoreCase);

    private static string BuildTeamsNativeUri(Uri uri)
    {
        if (uri.AbsolutePath.StartsWith("/l/", StringComparison.OrdinalIgnoreCase))
        {
            return "msteams:" + uri.PathAndQuery + uri.Fragment;
        }

        return "msteams://" + uri.Authority + uri.PathAndQuery + uri.Fragment;
    }

    private static bool IsGoogleMeet(string host, string path)
    {
        if (host == "meet.google.com")
        {
            if (!HasNonRootPath(path))
            {
                return false;
            }

            return !path.StartsWith("/about", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/pricing", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/landing", StringComparison.OrdinalIgnoreCase);
        }

        return host == "g.co" && path.StartsWith("/meet/", StringComparison.OrdinalIgnoreCase) && path.Length > "/meet/".Length;
    }

    private static bool IsWebexHost(string host) => IsDomainOrSubdomain(host, "webex.com");

    private static bool IsWebexMeetingPath(string path) =>
        path.Contains("/meet/", StringComparison.OrdinalIgnoreCase)
        || path.Contains("/join/", StringComparison.OrdinalIgnoreCase)
        || path.Contains("/wbxmjs/", StringComparison.OrdinalIgnoreCase)
        || path.Contains("/webappng/", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("/j.php", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("/e.php", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("/m.php", StringComparison.OrdinalIgnoreCase);

    private static bool IsSlackHost(string host) => IsDomainOrSubdomain(host, "slack.com");

    private static bool IsSlackHuddlePath(string path) =>
        path.StartsWith("/huddle/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/call/", StringComparison.OrdinalIgnoreCase);

    private static string? BuildSlackNativeUri(string path)
    {
        var match = SlackHuddlePathRegex().Match(path);
        if (!match.Success)
        {
            return null;
        }

        return $"slack://join-huddle?team={Uri.EscapeDataString(match.Groups[1].Value)}&id={Uri.EscapeDataString(match.Groups[2].Value)}";
    }

    private static bool IsDiscordMeeting(string host, string path)
    {
        if (host == "discord.gg")
        {
            return HasNonRootPath(path);
        }

        if (host is "discord.com" or "ptb.discord.com" or "canary.discord.com" or "discordapp.com")
        {
            return path.StartsWith("/channels/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/invite/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/events/", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string? BuildDiscordNativeUri(string path)
    {
        if (path.StartsWith("/channels/", StringComparison.OrdinalIgnoreCase))
        {
            return "discord://-" + path;
        }

        return null;
    }

    private static bool IsWherebyMeeting(string host, string path)
    {
        if (!IsDomainOrSubdomain(host, "whereby.com") || !HasNonRootPath(path))
        {
            return false;
        }

        return !path.StartsWith("/information", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/pricing", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/blog", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/user", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJitsiMeeting(string host, string path) =>
        (IsDomainOrSubdomain(host, "jit.si") || host == "8x8.vc") && HasNonRootPath(path);

    private static bool IsTencentMeeting(string host, string path)
    {
        if (IsDomainOrSubdomain(host, "meeting.tencent.com")
            || IsDomainOrSubdomain(host, "voovmeeting.com")
            || host == "wemeet.qq.com")
        {
            return path.StartsWith("/dm/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/s/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/p/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/j/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/dw/", StringComparison.OrdinalIgnoreCase)
                || HasNonRootPath(path);
        }

        return false;
    }

    private static string? BuildTencentNativeUri(Uri uri)
    {
        var code = GetQueryParam(uri.Query, "meeting_code");
        if (string.IsNullOrWhiteSpace(code))
        {
            var match = TencentNumericPathRegex().Match(uri.AbsolutePath);
            if (match.Success)
            {
                code = match.Groups[1].Value;
            }
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var digits = new string(code.Where(char.IsAsciiDigit).ToArray());
        return digits.Length >= 6 ? $"wemeet://page/inmeeting?meeting_code={digits}" : null;
    }

    private static bool IsFeishuMeeting(string host, string path)
    {
        if (host is "vc.feishu.cn" or "vc.larksuite.com" or "meetings.feishu.cn" or "meetings.larksuite.com")
        {
            return HasNonRootPath(path);
        }

        if (IsDomainOrSubdomain(host, "feishu.cn") || IsDomainOrSubdomain(host, "larksuite.com"))
        {
            return path.StartsWith("/vc/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/j/", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string? BuildFeishuNativeUri(string host, string path)
    {
        var match = NumericJoinPathRegex().Match(path);
        if (!match.Success)
        {
            return null;
        }

        var scheme = host.EndsWith("larksuite.com", StringComparison.Ordinal) ? "lark" : "feishu";
        return $"{scheme}://client/vc/join?meeting_no={match.Groups[1].Value}";
    }

    private static bool IsDingTalkMeeting(string host, string path)
    {
        if (host is "meeting.dingtalk.com" or "n.dingtalk.com")
        {
            return HasNonRootPath(path);
        }

        if (IsDomainOrSubdomain(host, "dingtalk.com"))
        {
            return path.StartsWith("/meeting/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/j/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/s/", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string? BuildDingTalkNativeUri(string path)
    {
        var match = AlphanumericJoinPathRegex().Match(path);
        if (!match.Success)
        {
            return null;
        }

        return $"dingtalk://dingtalkclient/page/videoconf?confId={Uri.EscapeDataString(match.Groups[1].Value)}";
    }

    private static bool TryClassifyOtherMeeting(string host, string path, out string displayName)
    {
        if (IsDomainOrSubdomain(host, "chime.aws") && HasNonRootPath(path))
        {
            displayName = "Amazon Chime";
            return true;
        }

        if ((host is "gotomeet.me" or "meet.goto.com" || IsDomainOrSubdomain(host, "gotomeeting.com")) && HasNonRootPath(path))
        {
            displayName = "GoTo Meeting";
            return true;
        }

        if (IsDomainOrSubdomain(host, "bluejeans.com") && HasNonRootPath(path))
        {
            displayName = "BlueJeans";
            return true;
        }

        if (host == "join.skype.com" && HasNonRootPath(path))
        {
            displayName = "Skype";
            return true;
        }

        if (host == "meet.ringcentral.com" && HasNonRootPath(path))
        {
            displayName = "RingCentral";
            return true;
        }

        if (host is "meet.zoho.com" or "meet.zoho.eu" or "meet.zoho.com.cn" && HasNonRootPath(path))
        {
            displayName = "Zoho Meeting";
            return true;
        }

        if ((IsDomainOrSubdomain(host, "daily.co") || host == "app.gather.town") && HasNonRootPath(path))
        {
            displayName = "Meeting Link";
            return true;
        }

        if (host == "gather.town" && path.StartsWith("/app/", StringComparison.OrdinalIgnoreCase))
        {
            displayName = "Gather";
            return true;
        }

        if (host == "cal.com" && path.StartsWith("/video/", StringComparison.OrdinalIgnoreCase))
        {
            displayName = "Cal Video";
            return true;
        }

        if (host.StartsWith("meet.", StringComparison.Ordinal) && HasNonRootPath(path))
        {
            displayName = "Meeting Link";
            return true;
        }

        displayName = string.Empty;
        return false;
    }

    private static string? GetQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        var span = query.AsSpan();
        if (span[0] == '?')
        {
            span = span[1..];
        }

        while (!span.IsEmpty)
        {
            var amp = span.IndexOf('&');
            ReadOnlySpan<char> part;
            if (amp >= 0)
            {
                part = span[..amp];
                span = span[(amp + 1)..];
            }
            else
            {
                part = span;
                span = ReadOnlySpan<char>.Empty;
            }

            var eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var paramKey = part[..eq];
            if (paramKey.Equals(key.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(part[(eq + 1)..].ToString());
            }
        }

        return null;
    }
}
