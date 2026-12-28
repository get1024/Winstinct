using System.Text;
using Winstinct.Core.DeepLinks;

namespace Winstinct.Core.Tests.DeepLinks;

public class DeepLinksTests : IDisposable
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 28, 12, 30, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public DeepLinksTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-deeplinks-tests-{Guid.NewGuid():N}");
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

    [Theory]
    [InlineData(DeepLinkTargetKind.Command, "search-emoji")]
    [InlineData(DeepLinkTargetKind.Settings, "appearance")]
    [InlineData(DeepLinkTargetKind.Quicklink, "builtin-github")]
    [InlineData(DeepLinkTargetKind.Snippet, "daily-standup")]
    [InlineData(DeepLinkTargetKind.Note, "meeting-notes")]
    [InlineData(DeepLinkTargetKind.WindowCommand, "left-half")]
    [InlineData(DeepLinkTargetKind.SystemAction, "lock-screen")]
    [InlineData(DeepLinkTargetKind.CustomCommand, "deploy-staging")]
    [InlineData(DeepLinkTargetKind.FileSearch, "quarterly-report")]
    public void BuildAndParseRoundTripsAllTargetKindsWithArgumentsFallbackAndContext(
        DeepLinkTargetKind kind,
        string targetId)
    {
        const string contextJson = """{"source":"cli","tags":["a","中文"]}""";
        var built = DeepLinkParser.Build(
            kind,
            targetId,
            fallbackText: "hello world & 窗口",
            arguments: ["first arg", "second=val&x=1", "第三参数"],
            contextJson: contextJson);

        Assert.StartsWith("winstinct://", built, StringComparison.Ordinal);

        var parsed = DeepLinkParser.Parse(built);
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(targetId, parsed.TargetId);
        Assert.Equal("hello world & 窗口", parsed.FallbackText);
        Assert.Equal(["first arg", "second=val&x=1", "第三参数"], parsed.Arguments);
        Assert.Equal(contextJson, parsed.ContextJson);
        Assert.Equal(built, parsed.RawUri);
    }

    [Fact]
    public void SettingsAndFileSearchAllowEmptyTargetIdWhileActionKindsRequireTargetId()
    {
        var settings = DeepLinkParser.Parse("winstinct://settings");
        Assert.Equal(DeepLinkTargetKind.Settings, settings.Kind);
        Assert.Equal(string.Empty, settings.TargetId);

        var fileSearch = DeepLinkParser.Parse("WINSTINCT://file-search?fallbackText=invoice+2026");
        Assert.Equal(DeepLinkTargetKind.FileSearch, fileSearch.Kind);
        Assert.Equal(string.Empty, fileSearch.TargetId);
        Assert.Equal("invoice 2026", fileSearch.FallbackText);

        Assert.False(DeepLinkParser.TryParse("winstinct://system-action/", out _, out var sysErr));
        Assert.NotNull(sysErr);
        Assert.False(DeepLinkParser.TryParse("winstinct://custom-command", out _, out _));
        Assert.False(DeepLinkParser.TryParse("winstinct://quicklink", out _, out _));
        Assert.False(DeepLinkParser.TryParse("winstinct://snippet", out _, out _));
        Assert.False(DeepLinkParser.TryParse("winstinct://window-command", out _, out _));
        Assert.False(DeepLinkParser.TryParse("winstinct://command", out _, out _));
    }

    [Fact]
    public void Strict64KbPayloadAndContextCapsAreEnforcedInUtf8Bytes()
    {
        // Exact 65536-byte URI succeeds.
        const string prefix = "winstinct://file-search?fallbackText=";
        var exactPad = new string('a', DeepLinkParser.MaxPayloadBytes - Encoding.UTF8.GetByteCount(prefix));
        var exactUri = prefix + exactPad;
        Assert.Equal(DeepLinkParser.MaxPayloadBytes, Encoding.UTF8.GetByteCount(exactUri));
        Assert.True(DeepLinkParser.TryParse(exactUri, out var parsedExact, out var errExact));
        Assert.Null(errExact);
        Assert.Equal(exactPad, parsedExact!.FallbackText);

        // 65537-byte URI is rejected.
        var overUri = exactUri + "b";
        Assert.Equal(DeepLinkParser.MaxPayloadBytes + 1, Encoding.UTF8.GetByteCount(overUri));
        Assert.False(DeepLinkParser.TryParse(overUri, out _, out var errOver));
        Assert.Contains("65536", errOver, StringComparison.Ordinal);

        // Multi-byte UTF-8 characters (3 bytes each) trigger 64KB cap even when char length < 65536.
        var cjkPayload = new string('中', 22_000); // 66,000 UTF-8 bytes > 65,536
        Assert.False(DeepLinkParser.TryParse(prefix + cjkPayload, out _, out _));

        // Build enforces 64KB cap on both contextJson and final URI.
        var oversizedContext = "{\"data\":\"" + new string('x', DeepLinkParser.MaxContextBytes) + "\"}";
        Assert.Throws<ArgumentException>(() =>
            DeepLinkParser.Build(DeepLinkTargetKind.Settings, "general", contextJson: oversizedContext));

        // Context that is <64KB raw JSON but expands >64KB after percent-encoding is also rejected by Build.
        var quoteHeavyContext = "{\"q\":\"" + new string('"', 25_000) + "\"}"; // raw < 64KB, escaped %22 > 64KB
        Assert.Throws<ArgumentException>(() =>
            DeepLinkParser.Build(DeepLinkTargetKind.Settings, "general", contextJson: quoteHeavyContext));
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://winstinct.dev/settings")]
    [InlineData("javascript:alert(1)")]
    [InlineData("winstinct://unknown-kind/foo")]
    [InlineData("winstinct://command/../escape")]
    [InlineData(@"winstinct://command/a\b")]
    [InlineData("winstinct://settings/general?context={not-json}")]
    [InlineData("winstinct://settings/general?fallbackText=%ZZ")]
    [InlineData("winstinct://settings/general?fallbackText=%2")]
    [InlineData("winstinct://command/search-emoji?arg0=invalid")]
    [InlineData("winstinct://command/search-emoji?arg999999=dos")]
    public void MalformedOrUnsafeUrisAreRejected(string badUri)
    {
        Assert.False(DeepLinkParser.TryParse(badUri, out var req, out var error));
        Assert.Null(req);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ConsentPolicyExhaustivelyClassifiesEveryTargetKindAndFailsClosed()
    {
        // Safe navigation targets
        Assert.Equal(DeepLinkRiskLevel.SafeNavigation, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Settings, "appearance"));
        Assert.Equal(DeepLinkRiskLevel.SafeNavigation, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.FileSearch));
        Assert.Equal(DeepLinkRiskLevel.SafeNavigation, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Note, "todo"));
        Assert.Equal(DeepLinkRiskLevel.SafeNavigation, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Command, "search-emoji"));
        Assert.Equal(DeepLinkRiskLevel.SafeNavigation, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Command, "clipboard-history"));

        // Risky targets requiring explicit consent
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.SystemAction, "restart"));
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.CustomCommand, "deploy"));
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.WindowCommand, "left-half"));
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Snippet, "sig"));
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Quicklink, "builtin-google"));
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Command, "paste-sequentially"));
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify(DeepLinkTargetKind.Command, "unknown-command"));

        // Unknown enum cast fails closed
        Assert.Equal(DeepLinkRiskLevel.RequiresConsent, DeepLinkConsentPolicy.Classify((DeepLinkTargetKind)999, "anything"));

        // Ensure every defined DeepLinkTargetKind enum value is explicitly handled
        foreach (var kind in Enum.GetValues<DeepLinkTargetKind>())
        {
            var level = DeepLinkConsentPolicy.Classify(kind, "arbitrary-target");
            Assert.True(level is DeepLinkRiskLevel.SafeNavigation or DeepLinkRiskLevel.RequiresConsent);
        }
    }

    [Fact]
    public void ConsentStorePersistsAlwaysAllowRulesAndIntegratesWithPolicy()
    {
        var storePath = Path.Combine(_tempRoot, "deeplink-consent.json");
        var store = new DeepLinkConsentStore(storePath, () => FixedTime);

        var safeReq = DeepLinkParser.Parse("winstinct://command/search-emoji");
        var riskyReq = DeepLinkParser.Parse("winstinct://custom-command/build-release");

        Assert.False(DeepLinkConsentPolicy.RequiresConsent(safeReq, store));
        Assert.True(DeepLinkConsentPolicy.RequiresConsent(riskyReq, store));
        Assert.False(store.IsAllowed(riskyReq));

        Assert.True(store.AllowAlways(riskyReq));
        Assert.False(store.AllowAlways(riskyReq)); // idempotent
        Assert.True(store.IsAllowed(DeepLinkTargetKind.CustomCommand, "BUILD-RELEASE"));
        Assert.False(DeepLinkConsentPolicy.RequiresConsent(riskyReq, store));
        Assert.Single(store.AllowedRules);
        Assert.Equal(FixedTime, store.AllowedRules[0].GrantedAtUtc);

        // Reload from disk and verify persistence.
        var reloaded = new DeepLinkConsentStore(storePath, () => FixedTime);
        Assert.True(reloaded.IsAllowed(riskyReq));
        Assert.Single(reloaded.AllowedRules);

        // Revoke rule and verify disk update.
        Assert.True(reloaded.Revoke(riskyReq));
        Assert.False(reloaded.Revoke(riskyReq));
        Assert.True(DeepLinkConsentPolicy.RequiresConsent(riskyReq, reloaded));

        var afterRevoke = new DeepLinkConsentStore(storePath, () => FixedTime);
        Assert.Empty(afterRevoke.AllowedRules);
        Assert.False(afterRevoke.IsAllowed(riskyReq));
    }

    [Fact]
    public void ConsentStoreRecoversGracefullyFromCorruptJson()
    {
        var storePath = Path.Combine(_tempRoot, "corrupt-consent.json");
        File.WriteAllText(storePath, "{ not valid json !!!");

        var store = new DeepLinkConsentStore(storePath, () => FixedTime);
        Assert.Empty(store.AllowedRules);
        Assert.True(store.AllowAlways(DeepLinkTargetKind.WindowCommand, "left-half"));
        Assert.True(store.IsAllowed(DeepLinkTargetKind.WindowCommand, "left-half"));
    }
}
