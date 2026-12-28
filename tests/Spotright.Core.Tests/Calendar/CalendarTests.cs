using Spotright.Core.Calendar;

namespace Spotright.Core.Tests.Calendar;

public sealed class CalendarTests
{
    [Theory]
    [InlineData("https://us02web.zoom.us/j/1234567890?pwd=abcXYZ", MeetingProvider.Zoom, "zoommtg://zoom.us/join?action=join&confno=1234567890&pwd=abcXYZ")]
    [InlineData("https://zoom.us/j/98765432101", MeetingProvider.Zoom, "zoommtg://zoom.us/join?action=join&confno=98765432101")]
    [InlineData("https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=1", MeetingProvider.MicrosoftTeams, "msteams:/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=1")]
    [InlineData("https://teams.live.com/meet/9312345678901", MeetingProvider.MicrosoftTeams, "msteams://teams.live.com/meet/9312345678901")]
    [InlineData("https://meet.google.com/abc-defg-hij", MeetingProvider.GoogleMeet, null)]
    [InlineData("https://g.co/meet/spotright-sync", MeetingProvider.GoogleMeet, null)]
    [InlineData("https://acme.webex.com/meet/alice", MeetingProvider.Webex, null)]
    [InlineData("https://app.slack.com/huddle/T012345/C098765", MeetingProvider.SlackHuddle, "slack://join-huddle?team=T012345&id=C098765")]
    [InlineData("https://discord.com/channels/111222/333444", MeetingProvider.Discord, "discord://-/channels/111222/333444")]
    [InlineData("https://discord.gg/spotright", MeetingProvider.Discord, null)]
    [InlineData("https://facetime.apple.com/join#v=1&p=abc&k=xyz", MeetingProvider.FaceTime, null)]
    [InlineData("https://whereby.com/spotright-design", MeetingProvider.Whereby, null)]
    [InlineData("https://meet.jit.si/SpotrightDailyStandup", MeetingProvider.Jitsi, null)]
    [InlineData("https://8x8.vc/spotright/architecture", MeetingProvider.Jitsi, null)]
    [InlineData("https://meeting.tencent.com/p/876543210", MeetingProvider.TencentMeeting, "wemeet://page/inmeeting?meeting_code=876543210")]
    [InlineData("https://meeting.tencent.com/dm/aBcDeFgHiJ", MeetingProvider.TencentMeeting, null)]
    [InlineData("https://voovmeeting.com/dm/xyz12345", MeetingProvider.TencentMeeting, null)]
    [InlineData("https://vc.feishu.cn/j/123456789", MeetingProvider.Feishu, "feishu://client/vc/join?meeting_no=123456789")]
    [InlineData("https://vc.larksuite.com/j/987654321", MeetingProvider.Feishu, "lark://client/vc/join?meeting_no=987654321")]
    [InlineData("https://meeting.dingtalk.com/j/room2026", MeetingProvider.DingTalk, "dingtalk://dingtalkclient/page/videoconf?confId=room2026")]
    [InlineData("https://chime.aws/1234567890", MeetingProvider.Other, null)]
    [InlineData("https://meet.goto.com/987654321", MeetingProvider.Other, null)]
    [InlineData("https://meet.company.internal/weekly", MeetingProvider.Other, null)]
    public void MeetingLinkExtractorRecognizesAllProvidersAndNativeHandoffs(
        string url,
        MeetingProvider expectedProvider,
        string? expectedNativeUri)
    {
        var match = MeetingLinkExtractor.Extract(url);

        Assert.NotNull(match);
        Assert.Equal(expectedProvider, match.Provider);
        Assert.Equal(url, match.Url);
        Assert.Equal(expectedNativeUri, match.NativeLaunchUri);
        Assert.False(string.IsNullOrWhiteSpace(match.DisplayName));
    }

    [Fact]
    public void MeetingLinkExtractorStripsHtmlDecodesEntitiesUnwrapsSafeLinksAndPrioritizesKnownProviders()
    {
        var stripped = MeetingLinkExtractor.StripHtml(
            "<style>.x{color:red}</style><p>Agenda &amp; Notes</p><br/><div>Join &nbsp; <b>now</b></div><script>alert(1)</script>");
        Assert.Equal("Agenda & Notes\n\nJoin now", stripped);

        // Extracts href inside anchor tags even when visible text is "Click here".
        var htmlInvite = """
            <div>
              <p>Docs: <a href="https://docs.google.com/document/d/abc">Agenda</a></p>
              <p>Backup: https://chime.aws/555111222</p>
              <p>Primary: <a href="https://us02web.zoom.us/j/5556667777?pwd=myPass&amp;from=cal">Join Zoom</a></p>
            </div>
            """;

        var best = MeetingLinkExtractor.Extract(null, null, htmlInvite);
        Assert.NotNull(best);
        Assert.Equal(MeetingProvider.Zoom, best.Provider);
        Assert.Equal("https://us02web.zoom.us/j/5556667777?pwd=myPass&from=cal", best.Url);
        Assert.Equal("zoommtg://zoom.us/join?action=join&confno=5556667777&pwd=myPass", best.NativeLaunchUri);

        // Preserves angle-bracketed plain-text URLs and trims trailing punctuation.
        var outlookPlain = "Please join at <https://meet.google.com/xyz-abcd-efg>.";
        var plainMatch = MeetingLinkExtractor.Extract(outlookPlain);
        Assert.NotNull(plainMatch);
        Assert.Equal(MeetingProvider.GoogleMeet, plainMatch.Provider);
        Assert.Equal("https://meet.google.com/xyz-abcd-efg", plainMatch.Url);

        // Unwraps Microsoft Safe Links.
        var safeLink = "https://nam01.safelinks.protection.outlook.com/?url=https%3A%2F%2Fteams.microsoft.com%2Fl%2Fmeetup-join%2F19%253ameeting_123&data=05";
        var unwrapped = MeetingLinkExtractor.Extract(safeLink);
        Assert.NotNull(unwrapped);
        Assert.Equal(MeetingProvider.MicrosoftTeams, unwrapped.Provider);
        Assert.StartsWith("msteams:/l/meetup-join/", unwrapped.NativeLaunchUri, StringComparison.Ordinal);

        // Ignores non-meeting web URLs.
        Assert.Null(MeetingLinkExtractor.Extract("https://github.com/spotright/spotright", "https://example.com/logo.png"));
    }

    [Fact]
    public void IcsParserHandlesLineFoldingUnescapingTimezonesAllDayCancelledAndNestedValarm()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "X-WR-CALNAME:Engineering\\, Core\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:America/New_York\r\n" +
            "BEGIN:STANDARD\r\n" +
            "DTSTART:19701101T020000\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:evt-folded-1\r\n" +
            "DTSTART;TZID=America/New_York:20260511T100000\r\n" +
            "DTEND;TZID=America/New_York:20260511T104500\r\n" +
            "SUMMARY:Design Review\\; Wave\r\n" +
            " 3 Architecture\r\n" +
            "LOCATION:Room 4B\r\n" +
            "DESCRIPTION:Join Zoom:\\nhttps://us02web.zoom.us/j/123456\r\n" +
            "\t7890?pwd=topsecret\r\n" +
            "ATTENDEE;CN=\"Alice Chen\":mailto:alice@spotright.dev\r\n" +
            "ATTENDEE;CN=bob@spotright.dev:mailto:bob@spotright.dev\r\n" +
            "BEGIN:VALARM\r\n" +
            "ACTION:DISPLAY\r\n" +
            "DESCRIPTION:Reminder 10 minutes before\r\n" +
            "END:VALARM\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:evt-allday-2\r\n" +
            "DTSTART;VALUE=DATE:20260512\r\n" +
            "DTEND;VALUE=DATE:20260513\r\n" +
            "SUMMARY:Company Offsite\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:evt-cancelled-3\r\n" +
            "DTSTART:20260511T160000Z\r\n" +
            "DTEND:20260511T163000Z\r\n" +
            "SUMMARY:Cancelled Sync\r\n" +
            "STATUS:CANCELLED\r\n" +
            "URL:https://meet.google.com/aaa-bbbb-ccc\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var unfolded = IcsParser.UnfoldLines(ics);
        Assert.Contains(unfolded, l => l == "SUMMARY:Design Review\\; Wave3 Architecture");
        Assert.Contains(unfolded, l => l == "DESCRIPTION:Join Zoom:\\nhttps://us02web.zoom.us/j/1234567890?pwd=topsecret");

        var events = IcsParser.Parse(
            ics,
            new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 14, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(3, events.Count);

        var design = Assert.Single(events, e => e.Id == "evt-folded-1");
        Assert.Equal("Engineering, Core", design.CalendarName);
        Assert.Equal("Design Review; Wave3 Architecture", design.Title);
        // 2026-05-11 is EDT (UTC-4), so 10:00 America/New_York == 14:00Z.
        Assert.Equal(new DateTimeOffset(2026, 5, 11, 14, 0, 0, TimeSpan.Zero), design.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 5, 11, 14, 45, 0, TimeSpan.Zero), design.EndUtc);
        // VALARM description must not overwrite event notes.
        Assert.Contains("https://us02web.zoom.us/j/1234567890?pwd=topsecret", design.Notes);
        Assert.NotNull(design.MeetingLink);
        Assert.Equal(MeetingProvider.Zoom, design.MeetingLink.Provider);
        Assert.Equal("zoommtg://zoom.us/join?action=join&confno=1234567890&pwd=topsecret", design.MeetingLink.NativeLaunchUri);
        Assert.Equal(["Alice Chen <alice@spotright.dev>", "bob@spotright.dev"], design.Attendees);

        var allDay = Assert.Single(events, e => e.Id == "evt-allday-2");
        Assert.True(allDay.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero), allDay.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero), allDay.EndUtc);

        var cancelled = Assert.Single(events, e => e.Id == "evt-cancelled-3");
        Assert.True(cancelled.IsCancelled);
        Assert.NotNull(cancelled.MeetingLink);
        Assert.Equal(MeetingProvider.GoogleMeet, cancelled.MeetingLink.Provider);
    }

    [Fact]
    public void IcsParserExpandsDailyAndWeeklyRRuleWithIntervalCountUntilExdateAndAncientFastForward()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:daily-standup\r\n" +
            "DTSTART:20260501T090000Z\r\n" +
            "DTEND:20260501T091500Z\r\n" +
            "SUMMARY:Daily Standup\r\n" +
            "RRULE:FREQ=DAILY;INTERVAL=2;COUNT=4\r\n" +
            "EXDATE:20260505T090000Z\r\n" +
            "URL:https://meet.jit.si/Standup\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:weekly-sync\r\n" +
            "DTSTART:20260504T150000Z\r\n" +
            "DURATION:PT30M\r\n" +
            "SUMMARY:Weekly Mon/Wed Sync\r\n" +
            "RRULE:FREQ=WEEKLY;INTERVAL=1;BYDAY=MO,WE;UNTIL=20260513T235959Z\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:ancient-daily\r\n" +
            "DTSTART:20100101T080000Z\r\n" +
            "DTEND:20100101T083000Z\r\n" +
            "SUMMARY:Long Running Check-in\r\n" +
            "RRULE:FREQ=DAILY;INTERVAL=1\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var events = IcsParser.Parse(
            ics,
            new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 15, 0, 0, 0, TimeSpan.Zero));

        // Daily standup: May 1, May 3, [May 5 excluded by EXDATE], May 7 => 3 occurrences.
        var daily = events.Where(e => e.Id.StartsWith("daily-standup#", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, daily.Count);
        Assert.Equal(
            [
                new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 3, 9, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 7, 9, 0, 0, TimeSpan.Zero),
            ],
            daily.Select(e => e.StartUtc).ToArray());

        // Weekly Mon/Wed from May 4 through May 13 => May 4 (Mon), May 6 (Wed), May 11 (Mon), May 13 (Wed).
        var weekly = events.Where(e => e.Id.StartsWith("weekly-sync#", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, weekly.Count);
        Assert.Equal(
            [
                new DateTimeOffset(2026, 5, 4, 15, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 6, 15, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 11, 15, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 13, 15, 0, 0, TimeSpan.Zero),
            ],
            weekly.Select(e => e.StartUtc).ToArray());
        Assert.All(weekly, e => Assert.Equal(TimeSpan.FromMinutes(30), e.EndUtc - e.StartUtc));

        // Ancient daily series starting in 2010 fast-forwards cleanly to the 14-day window in May 2026.
        var ancient = events.Where(e => e.Id.StartsWith("ancient-daily#", StringComparison.Ordinal)).ToList();
        Assert.Equal(14, ancient.Count);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero), ancient[0].StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 5, 14, 8, 0, 0, TimeSpan.Zero), ancient[^1].StartUtc);
    }

    [Fact]
    public void ScheduleEngineFindsJoinableMeetingGroupsByDayAcrossTimezonesAndSearches()
    {
        var now = new DateTimeOffset(2026, 5, 11, 14, 50, 0, TimeSpan.Zero);
        var zoomLink = MeetingLinkExtractor.Extract("https://zoom.us/j/111222333");
        var meetLink = MeetingLinkExtractor.Extract("https://meet.google.com/abc-defg-hij");

        var ended = MakeEvent("e1", "Past Meeting", now.AddHours(-2), now.AddHours(-1), zoomLink);
        var inProgress = MakeEvent("e2", "Long Review", now.AddMinutes(-50), now.AddMinutes(10), zoomLink);
        var startingSoon = MakeEvent("e3", "Quick Standup", now.AddMinutes(5), now.AddMinutes(35), meetLink);
        var cancelledSoon = MakeEvent("e4", "Cancelled Soon", now.AddMinutes(1), now.AddMinutes(30), zoomLink, isCancelled: true);
        var allDay = MakeEvent("e5", "All Day Summit", new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero), zoomLink, isAllDay: true);
        var laterMeeting = MakeEvent("e6", "Tomorrow Architecture", now.AddHours(20), now.AddHours(21), meetLink);

        var allEvents = new[] { ended, inProgress, startingSoon, cancelledSoon, allDay, laterMeeting };

        // At 14:50 with 15m window: startingSoon (5m away) beats inProgress (started 50m ago); cancelled & all-day skipped.
        var joinable = CalendarScheduleEngine.GetJoinableMeeting(allEvents, now, joinWindowMinutes: 15);
        Assert.NotNull(joinable);
        Assert.Equal("e3", joinable.Id);

        // With 2m window, startingSoon (5m away) is outside window -> falls back to active in-progress meeting.
        var activeOnly = CalendarScheduleEngine.GetJoinableMeeting(allEvents, now, joinWindowMinutes: 2);
        Assert.NotNull(activeOnly);
        Assert.Equal("e2", activeOnly.Id);

        // GroupByDay in Asia/Tokyo (UTC+9): 2026-05-11T14:50Z is 2026-05-11 23:50 JST,
        // so startingSoon (14:55Z = 23:55 JST) is on May 11 JST and spills onto May 12 JST (00:25 JST)!
        var tokyoTz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var twoDayGroups = CalendarScheduleEngine.GroupByDay(allEvents, tokyoTz, CalendarSpan.TwoDays, now);
        Assert.Equal(2, twoDayGroups.Count);
        Assert.Equal(new DateOnly(2026, 5, 11), twoDayGroups[0].Date);
        Assert.Equal(new DateOnly(2026, 5, 12), twoDayGroups[1].Date);
        // Cancelled event excluded by default; all-day sorted first on May 11.
        Assert.DoesNotContain(twoDayGroups[0].Events, e => e.Id == "e4");
        Assert.Equal("e5", twoDayGroups[0].Events[0].Id);
        Assert.Contains(twoDayGroups[1].Events, e => e.Id == "e3");
        Assert.Contains(twoDayGroups[1].Events, e => e.Id == "e6");

        var todayOnly = CalendarScheduleEngine.GroupByDay(allEvents, tokyoTz, CalendarSpan.Today, now);
        Assert.Single(todayOnly);

        var sevenDays = CalendarScheduleEngine.GroupByDay(allEvents, tokyoTz, CalendarSpan.SevenDays, now, includeEmptyDays: true);
        Assert.Equal(7, sevenDays.Count);

        // Fuzzy search via Spotright.Core.Search.
        var found = CalendarScheduleEngine.SearchEvents(allEvents, "arch");
        Assert.Single(found);
        Assert.Equal("e6", found[0].Id);
    }

    [Fact]
    public void AutoJoinPolicyEnforcesKnownServicesWindowAndSingleJoinPerEventId()
    {
        var now = new DateTimeOffset(2026, 5, 11, 10, 0, 0, TimeSpan.Zero);
        var zoomEvent = MakeEvent("m-zoom", "Zoom Call", now.AddMinutes(3), now.AddMinutes(33), MeetingLinkExtractor.Extract("https://zoom.us/j/999888777"));
        var otherEvent = MakeEvent("m-other", "Chime Call", now.AddMinutes(2), now.AddMinutes(32), MeetingLinkExtractor.Extract("https://chime.aws/123456"));
        var farEvent = MakeEvent("m-far", "Later Zoom", now.AddMinutes(20), now.AddMinutes(50), MeetingLinkExtractor.Extract("https://zoom.us/j/111222333"));

        var policy = new AutoJoinPolicy(joinWindowMinutes: 5, knownServicesOnly: true, enabled: true);

        Assert.True(policy.ShouldAutoJoin(zoomEvent, now));
        Assert.False(policy.ShouldAutoJoin(otherEvent, now)); // KnownServicesOnly blocks Other
        Assert.False(policy.ShouldAutoJoin(farEvent, now));   // Outside 5-minute window

        // SelectNextAutoJoin with markAsJoined=true joins once and suppresses repeats.
        var firstClaim = policy.SelectNextAutoJoin([otherEvent, zoomEvent, farEvent], now, markAsJoined: true);
        Assert.NotNull(firstClaim);
        Assert.Equal("m-zoom", firstClaim.Id);
        Assert.True(policy.HasJoined("m-zoom"));
        Assert.False(policy.ShouldAutoJoin(zoomEvent, now));
        Assert.Null(policy.SelectNextAutoJoin([otherEvent, zoomEvent, farEvent], now, markAsJoined: true));

        // Allowing Other providers makes otherEvent eligible.
        policy.KnownServicesOnly = false;
        Assert.True(policy.ShouldAutoJoin(otherEvent, now));

        // Disabling policy blocks everything.
        policy.Enabled = false;
        Assert.False(policy.ShouldAutoJoin(otherEvent, now));

        // Resetting restores eligibility when re-enabled.
        policy.Enabled = true;
        policy.ResetJoined("m-zoom");
        Assert.False(policy.HasJoined("m-zoom"));
        Assert.True(policy.ShouldAutoJoin(zoomEvent, now));
    }

    [Fact]
    public void LocalCalendarStorePersistsEventsAndFeedsAtomicallyAndLoadsLocalIcsFeeds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "SpotrightTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var storePath = Path.Combine(tempDir, "calendar.json");
            var localIcsPath = Path.Combine(tempDir, "team.ics");
            File.WriteAllText(localIcsPath,
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\n" +
                "UID:ics-local-1\r\nDTSTART:20260511T160000Z\r\nDTEND:20260511T170000Z\r\n" +
                "SUMMARY:ICS Team Demo\r\nURL:https://meet.google.com/abc-defg-hij\r\n" +
                "END:VEVENT\r\nEND:VCALENDAR\r\n");

            var fixedNow = new DateTimeOffset(2026, 5, 11, 12, 0, 0, TimeSpan.Zero);
            var store = new LocalCalendarStore(storePath, () => fixedNow);

            var created = store.CreateEvent(new EventDraft(
                "1:1 with Sarah",
                new DateTimeOffset(2026, 5, 11, 15, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 11, 15, 30, 0, TimeSpan.Zero),
                Location: "https://us02web.zoom.us/j/1234567890",
                Attendees: ["sarah@spotright.dev"]));

            Assert.NotNull(created.MeetingLink);
            Assert.Equal(MeetingProvider.Zoom, created.MeetingLink.Provider);

            var remoteFeed = store.AddFeed("Work Remote", "https://calendar.example.com/work.ics", "#10B981");
            var localFeed = store.AddFeed("Team File", localIcsPath, "#F59E0B");
            Assert.True(remoteFeed.IsRemoteUrl);
            Assert.False(localFeed.IsRemoteUrl);

            // Reload from disk in a brand-new instance.
            var reloaded = new LocalCalendarStore(storePath, () => fixedNow);
            Assert.Single(reloaded.GetEvents());
            Assert.Equal(2, reloaded.GetFeeds().Count);

            var combined = reloaded.GetCombinedLocalEvents(
                new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero));
            Assert.Equal(2, combined.Count);
            Assert.Equal("1:1 with Sarah", combined[0].Title);
            Assert.Equal("ICS Team Demo", combined[1].Title);
            Assert.Equal("Team File", combined[1].CalendarName);

            // Disabling local feed excludes its events.
            Assert.True(reloaded.SetFeedEnabled(localFeed.Id, false));
            var afterDisable = reloaded.GetCombinedLocalEvents(
                new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero));
            Assert.Single(afterDisable);

            Assert.True(reloaded.DeleteEvent(created.Id));
            Assert.True(reloaded.RemoveFeed(remoteFeed.Id));
            Assert.Empty(reloaded.GetEvents());
            Assert.Single(reloaded.GetFeeds());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static CalendarEvent MakeEvent(
        string id,
        string title,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        MeetingLinkMatch? link,
        bool isAllDay = false,
        bool isCancelled = false) =>
        new(
            id,
            title,
            startUtc,
            endUtc,
            Location: null,
            Notes: null,
            link,
            CalendarName: "Work",
            ColorHex: "#3B82F6",
            IsAllDay: isAllDay,
            IsCancelled: isCancelled,
            Attendees: []);
}
