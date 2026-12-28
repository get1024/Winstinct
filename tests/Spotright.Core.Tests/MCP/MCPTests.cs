using System.Text.Json;
using Spotright.Core.MCP;

namespace Spotright.Core.Tests.MCP;

public sealed class MCPTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 11, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public MCPTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"spotright-mcp-tests-{Guid.NewGuid():N}");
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
            // Best-effort cleanup.
        }
    }

    // -------------------------------------------------------------------------
    // MCPSlug & @handle Extraction
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("github", true)]
    [InlineData("filesystem", true)]
    [InlineData("my-server-1", true)]
    [InlineData("local_db_2", true)]
    [InlineData("a", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("GitHub", false)]
    [InlineData("-leading", false)]
    [InlineData("trailing-", false)]
    [InlineData("_leading", false)]
    [InlineData("trailing_", false)]
    [InlineData("double__underscore", false)]
    [InlineData("has space", false)]
    [InlineData("bad/slash", false)]
    [InlineData("@github", false)]
    public void SlugValidatesCanonicalHandles(string handle, bool expected)
    {
        Assert.Equal(expected, MCPSlug.IsValidHandle(handle));
    }

    [Theory]
    [InlineData("@GitHub", "github")]
    [InlineData("  My Local Filesystem! ", "my-local-filesystem")]
    [InlineData("double__underscore", "double_underscore")]
    [InlineData("---alpha_beta---", "alpha_beta")]
    [InlineData("!!!", "")]
    public void SlugNormalizesRawNamesToCanonicalHandles(string raw, string expected)
    {
        var normalized = MCPSlug.NormalizeHandle(raw);
        Assert.Equal(expected, normalized);
        if (expected.Length > 0)
        {
            Assert.True(MCPSlug.IsValidHandle(normalized));
        }
    }

    [Fact]
    public void ExtractMentionedHandlesFindsDistinctHandlesAndIgnoresEmails()
    {
        const string prompt = "Check @GitHub issues, read @filesystem/docs, email dev@example.com or user.name@github.com, and ask @github again (@my_db).";
        var handles = MCPSlug.ExtractMentionedHandles(prompt);

        Assert.Equal(["github", "filesystem", "my_db"], handles);
    }

    [Fact]
    public void ExtractMentionedHandlesSupportsCjkBoundariesAndIgnoresBareAt()
    {
        const string prompt = "请用@github和（@notion）总结一下，不要匹配 @ 或 test@notion.so！";
        var handles = MCPSlug.ExtractMentionedHandles(prompt);

        Assert.Equal(["github", "notion"], handles);
    }

    // -------------------------------------------------------------------------
    // MCPProtocol JSON-RPC 2.0 & Tool Namespacing
    // -------------------------------------------------------------------------

    [Fact]
    public void BuildInitializeToolsListAndToolCallProduceValidJsonRpc20Payloads()
    {
        var initJson = MCPProtocol.BuildInitializeRequest(1, clientName: "Spotright", clientVersion: "1.2.0");
        using (var doc = JsonDocument.Parse(initJson))
        {
            var root = doc.RootElement;
            Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, root.GetProperty("id").GetInt64());
            Assert.Equal("initialize", root.GetProperty("method").GetString());
            Assert.Equal("Spotright", root.GetProperty("params").GetProperty("clientInfo").GetProperty("name").GetString());
            Assert.Equal("1.2.0", root.GetProperty("params").GetProperty("clientInfo").GetProperty("version").GetString());
        }

        var listJson = MCPProtocol.BuildToolsListRequest("req-list-1", cursor: "page2");
        using (var doc = JsonDocument.Parse(listJson))
        {
            var root = doc.RootElement;
            Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
            Assert.Equal("req-list-1", root.GetProperty("id").GetString());
            Assert.Equal("tools/list", root.GetProperty("method").GetString());
            Assert.Equal("page2", root.GetProperty("params").GetProperty("cursor").GetString());
        }

        var callJson = MCPProtocol.BuildToolCallRequest(42, "list_issues", """{"owner":"spotright","state":"open"}""");
        using (var doc = JsonDocument.Parse(callJson))
        {
            var root = doc.RootElement;
            Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
            Assert.Equal(42, root.GetProperty("id").GetInt64());
            Assert.Equal("tools/call", root.GetProperty("method").GetString());
            Assert.Equal("list_issues", root.GetProperty("params").GetProperty("name").GetString());
            Assert.Equal("open", root.GetProperty("params").GetProperty("arguments").GetProperty("state").GetString());
        }

        // Rejects non-object arguments JSON.
        Assert.Throws<ArgumentException>(() => MCPProtocol.BuildToolCallRequest(43, "list_issues", "[1,2,3]"));
    }

    [Fact]
    public void ParseResponseToolsListAndToolCallResultHandleSuccessAndErrors()
    {
        const string toolsResponse = """
            {
              "jsonrpc": "2.0",
              "id": 2,
              "result": {
                "tools": [
                  {
                    "name": "read_file",
                    "description": "Reads a UTF-8 file",
                    "inputSchema": {
                      "type": "object",
                      "properties": { "path": { "type": "string" } },
                      "required": ["path"]
                    }
                  }
                ]
              }
            }
            """;

        var envelope = MCPProtocol.ParseResponse(toolsResponse);
        Assert.True(envelope.IsSuccess);
        Assert.Equal("2", envelope.Id);
        Assert.NotNull(envelope.ResultJson);

        var tools = MCPProtocol.ParseToolsList("FileSystem", toolsResponse);
        var tool = Assert.Single(tools);
        Assert.Equal("filesystem", tool.ServerHandle);
        Assert.Equal("read_file", tool.Name);
        Assert.Equal("Reads a UTF-8 file", tool.Description);
        Assert.Contains("\"path\"", tool.InputSchemaJson, StringComparison.Ordinal);

        const string callResponse = """
            {
              "jsonrpc": "2.0",
              "id": "call-7",
              "result": {
                "isError": false,
                "content": [
                  { "type": "text", "text": "Line 1" },
                  { "type": "resource", "resource": { "uri": "file:///a.txt", "text": "Line 2" } },
                  { "type": "image", "mimeType": "image/png", "data": "iVBORw0=" }
                ]
              }
            }
            """;

        var callResult = MCPProtocol.ParseToolCallResult(callResponse);
        Assert.False(callResult.IsError);
        Assert.Equal(3, callResult.Content.Count);
        Assert.Equal("Line 1\nLine 2", callResult.CombinedText);
        Assert.Equal("image/png", callResult.Content[2].MimeType);

        const string errorResponse = """
            {
              "jsonrpc": "2.0",
              "id": 9,
              "error": { "code": -32601, "message": "Method not found", "data": { "method": "bad" } }
            }
            """;

        var parsedError = MCPProtocol.ParseResponse(errorResponse);
        Assert.False(parsedError.IsSuccess);
        Assert.Equal(-32601, parsedError.Error!.Code);
        Assert.Equal("Method not found", parsedError.Error.Message);
        Assert.Contains("\"bad\"", parsedError.Error.DataJson, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => MCPProtocol.ParseToolsList("github", errorResponse));
        Assert.Throws<FormatException>(() => MCPProtocol.ParseResponse("""{"jsonrpc":"1.0","id":1,"result":{}}"""));
    }

    [Fact]
    public void NamespaceAndSplitToolNameRoundTripsIncludingDoubleUnderscoreToolNames()
    {
        var namespaced = MCPProtocol.NamespaceToolName("GitHub", "get__pull__request");
        Assert.Equal("github__get__pull__request", namespaced);

        var split = MCPProtocol.SplitToolName(namespaced);
        Assert.NotNull(split);
        Assert.Equal("github", split!.Value.ServerHandle);
        Assert.Equal("get__pull__request", split.Value.ToolName);

        Assert.Null(MCPProtocol.SplitToolName("plain_tool_without_namespace"));
        Assert.Null(MCPProtocol.SplitToolName("InvalidHandle__tool"));
        Assert.Null(MCPProtocol.SplitToolName("github__"));
    }

    // -------------------------------------------------------------------------
    // MCPOAuthPkce (RFC 7636 & RFC 8414)
    // -------------------------------------------------------------------------

    [Fact]
    public void PkceS256MatchesRfc7636AppendixBTestVector()
    {
        // RFC 7636 Appendix B canonical test vector.
        const string rfcVerifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string expectedChallenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

        Assert.Equal(expectedChallenge, MCPOAuthPkce.ComputeS256Challenge(rfcVerifier));
    }

    [Fact]
    public void PkceGeneratorsProduceValidHighEntropyVerifiersStatesAndAuthUrls()
    {
        var v1 = MCPOAuthPkce.GenerateCodeVerifier(64);
        var v2 = MCPOAuthPkce.GenerateCodeVerifier(64);
        Assert.Equal(64, v1.Length);
        Assert.NotEqual(v1, v2);
        Assert.DoesNotContain("=", v1, StringComparison.Ordinal);
        Assert.DoesNotContain("+", v1, StringComparison.Ordinal);
        Assert.DoesNotContain("/", v1, StringComparison.Ordinal);

        var challenge = MCPOAuthPkce.ComputeS256Challenge(v1);
        Assert.Equal(43, challenge.Length); // 32-byte SHA-256 -> 43 unpadded Base64URL chars.

        var s1 = MCPOAuthPkce.GenerateState();
        var s2 = MCPOAuthPkce.GenerateState();
        Assert.NotEqual(s1, s2);
        Assert.True(s1.Length >= 40);

        Assert.Throws<ArgumentOutOfRangeException>(() => MCPOAuthPkce.GenerateCodeVerifier(42));
        Assert.Throws<ArgumentOutOfRangeException>(() => MCPOAuthPkce.GenerateCodeVerifier(129));
        Assert.Throws<ArgumentOutOfRangeException>(() => MCPOAuthPkce.GenerateState(8));

        var authUrl = MCPOAuthPkce.BuildAuthorizationUrl(
            authorizationEndpoint: "https://auth.example.com/authorize",
            clientId: "spotright-desktop",
            redirectUri: "http://127.0.0.1:49152/callback",
            codeChallenge: challenge,
            state: s1,
            scopes: ["mcp:read", "mcp:tools"],
            resource: "https://mcp.example.com");

        Assert.StartsWith("https://auth.example.com/authorize?", authUrl, StringComparison.Ordinal);
        Assert.Contains("response_type=code", authUrl, StringComparison.Ordinal);
        Assert.Contains("code_challenge_method=S256", authUrl, StringComparison.Ordinal);
        Assert.Contains($"code_challenge={challenge}", authUrl, StringComparison.Ordinal);
        Assert.Contains($"state={s1}", authUrl, StringComparison.Ordinal);
        Assert.Contains("scope=mcp%3Aread%20mcp%3Atools", authUrl, StringComparison.Ordinal);
        Assert.Contains("resource=https%3A%2F%2Fmcp.example.com", authUrl, StringComparison.Ordinal);

        // Insecure non-loopback HTTP authorization endpoint is rejected.
        Assert.Throws<ArgumentException>(() => MCPOAuthPkce.BuildAuthorizationUrl(
            "http://auth.example.com/authorize", "cid", "http://127.0.0.1/cb", challenge, s1));
    }

    [Fact]
    public void ParseAuthorizationServerMetadataValidatesRfc8414AndEndpointPolicy()
    {
        const string validMetadata = """
            {
              "issuer": "https://auth.example.com",
              "authorization_endpoint": "https://auth.example.com/oauth/authorize",
              "token_endpoint": "https://auth.example.com/oauth/token",
              "registration_endpoint": "https://auth.example.com/oauth/register",
              "code_challenge_methods_supported": ["S256"],
              "scopes_supported": ["read", "write"],
              "response_types_supported": ["code"],
              "grant_types_supported": ["authorization_code", "refresh_token"]
            }
            """;

        var meta = MCPOAuthPkce.ParseAuthorizationServerMetadata(validMetadata);
        Assert.Equal("https://auth.example.com", meta.Issuer);
        Assert.Equal("https://auth.example.com/oauth/authorize", meta.AuthorizationEndpoint);
        Assert.Equal("https://auth.example.com/oauth/token", meta.TokenEndpoint);
        Assert.Equal("https://auth.example.com/oauth/register", meta.RegistrationEndpoint);
        Assert.True(meta.SupportsS256);
        Assert.Equal(["read", "write"], meta.ScopesSupported);

        Assert.Equal(
            "https://mcp.example.com/.well-known/oauth-authorization-server",
            MCPOAuthPkce.BuildWellKnownMetadataUrl("https://mcp.example.com/sse"));

        // Rejects insecure remote HTTP token_endpoint in metadata.
        const string insecureMetadata = """
            {
              "issuer": "https://auth.example.com",
              "authorization_endpoint": "https://auth.example.com/authorize",
              "token_endpoint": "http://evil.example.com/token"
            }
            """;
        Assert.Throws<FormatException>(() => MCPOAuthPkce.ParseAuthorizationServerMetadata(insecureMetadata));
    }

    // -------------------------------------------------------------------------
    // MCPTrustStore (Atomic 3-Way Trust Store)
    // -------------------------------------------------------------------------

    [Fact]
    public void TrustStorePersistsAlwaysAllowKeepsAllowOnceEphemeralAndSupportsRevocation()
    {
        var trustFile = Path.Combine(_tempRoot, "mcp-trust.json");
        var store = new MCPTrustStore(trustFile, () => BaseTime);

        // Safe-by-default: unknown tool returns Deny.
        Assert.Equal(MCPTrustDecision.Deny, store.GetDecision("github", "create_issue"));

        // AllowOnce is ephemeral and consumable.
        store.SetAllowOnce("github", "create_issue");
        Assert.Equal(MCPTrustDecision.AllowOnce, store.GetDecision("github", "create_issue"));
        Assert.Empty(store.ListAllowed());

        // Persisted AlwaysAllow survives store reload.
        Assert.True(store.SetAlwaysAllow("GitHub", "list_issues"));
        Assert.False(store.SetAlwaysAllow("github", "LIST_ISSUES")); // idempotent
        Assert.True(store.SetAlwaysAllow("filesystem", "read_file"));
        Assert.Equal(MCPTrustDecision.AlwaysAllow, store.GetDecision("github", "list_issues"));
        Assert.Equal(2, store.ListAllowed().Count);

        // Reload from disk: AlwaysAllow rules survive, AllowOnce does NOT.
        var reloaded = new MCPTrustStore(trustFile, () => BaseTime.AddHours(1));
        Assert.Equal(MCPTrustDecision.AlwaysAllow, reloaded.GetDecision("github", "list_issues"));
        Assert.Equal(MCPTrustDecision.AlwaysAllow, reloaded.GetDecision("filesystem", "read_file"));
        Assert.Equal(MCPTrustDecision.Deny, reloaded.GetDecision("github", "create_issue"));

        // ConsumeAllowOnce on original instance removes one-shot grant.
        Assert.True(store.ConsumeAllowOnce("github", "create_issue"));
        Assert.Equal(MCPTrustDecision.Deny, store.GetDecision("github", "create_issue"));

        // Revoke removes persisted grant and writes atomically.
        Assert.True(reloaded.Revoke("github", "list_issues"));
        Assert.Equal(MCPTrustDecision.Deny, reloaded.GetDecision("github", "list_issues"));
        Assert.Single(reloaded.ListAllowed());

        var afterRevoke = new MCPTrustStore(trustFile);
        Assert.Equal(MCPTrustDecision.Deny, afterRevoke.GetDecision("github", "list_issues"));
        Assert.Equal(MCPTrustDecision.AlwaysAllow, afterRevoke.GetDecision("filesystem", "read_file"));
    }
}
