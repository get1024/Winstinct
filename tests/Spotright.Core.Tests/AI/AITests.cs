using System.Text;
using System.Text.Json;
using Spotright.Core.AI;
using Spotright.Core.MCP;

namespace Spotright.Core.Tests.AI;

public sealed class AITests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public AITests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"spotright-ai-tests-{Guid.NewGuid():N}");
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
    // Models & Built-in Defaults
    // -------------------------------------------------------------------------

    [Fact]
    public void BuiltInProviderDefaultsContainExpectedSevenProvidersWithValidEndpoints()
    {
        var defaults = AIProviderConfig.BuiltInDefaults();
        Assert.Equal(7, defaults.Count);

        Assert.Contains(defaults, p => p.Kind == AIProviderKind.OpenAI && p.Id == "openai");
        Assert.Contains(defaults, p => p.Kind == AIProviderKind.Anthropic && p.Id == "anthropic");
        Assert.Contains(defaults, p => p.Kind == AIProviderKind.Gemini && p.Id == "gemini");
        Assert.Contains(defaults, p => p.Kind == AIProviderKind.OpenRouter && p.Id == "openrouter");
        Assert.Contains(defaults, p => p.Kind == AIProviderKind.Ollama && p.Id == "ollama");
        Assert.Contains(defaults, p => p.Kind == AIProviderKind.InstalledCli && p.CliExecutable == "codex");
        Assert.Contains(defaults, p => p.Kind == AIProviderKind.InstalledCli && p.CliExecutable == "claude");

        foreach (var provider in defaults.Where(p => p.Kind != AIProviderKind.InstalledCli))
        {
            Assert.True(AIEndpointPolicy.ValidateEndpoint(provider.BaseUrl, out var error), $"{provider.Id}: {error}");
        }
    }

    [Fact]
    public void BuiltInChatPresetsProvideDistinctIdsAndIncludeWebSearchPreset()
    {
        var presets = AIChatPreset.BuiltInPresets();
        Assert.True(presets.Count >= 4);
        Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(presets, p => p.WebSearchEnabled);
        Assert.All(presets, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.False(string.IsNullOrWhiteSpace(p.SystemPrompt));
            Assert.InRange(p.Temperature, 0.0, 2.0);
        });
    }

    // -------------------------------------------------------------------------
    // AIEndpointPolicy
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("https://api.anthropic.com/v1/messages")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta")]
    [InlineData("https://openrouter.ai/api/v1")]
    [InlineData("https://my-proxy.example.org:8443/v1?api-version=2025-01")]
    [InlineData("http://localhost:11434")]
    [InlineData("http://LOCALHOST:11434/api/chat")]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://[::1]:11434/api/chat")]
    [InlineData("https://localhost:8443/v1")]
    public void ValidateEndpointAcceptsHttpsAndLoopbackHttp(string url)
    {
        Assert.True(AIEndpointPolicy.ValidateEndpoint(url, out var error), error ?? "Expected valid endpoint.");
        Assert.Null(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("/v1/chat/completions")]
    [InlineData("http://api.openai.com/v1")]
    [InlineData("http://192.168.1.50:11434")]
    [InlineData("http://0.0.0.0:11434")]
    [InlineData("http://127.0.0.2:11434")]
    [InlineData("http://localhost.evil.com/v1")]
    [InlineData("http://evil-localhost:11434")]
    [InlineData("file:///etc/passwd")]
    [InlineData("file://localhost/C:/secret.txt")]
    [InlineData("ftp://files.example.com/model")]
    [InlineData("ws://localhost:11434/ws")]
    [InlineData("wss://api.openai.com/v1/realtime")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/plain,hello")]
    [InlineData("https://user:secret@api.openai.com/v1")]
    [InlineData("https://token@api.openai.com/v1")]
    [InlineData("https://@api.openai.com/v1")]
    [InlineData("http://admin:pass@localhost:11434")]
    [InlineData("https://api.openai.com/v1\nX-Injected: true")]
    [InlineData("https://api.openai.com/v1 bad")]
    public void ValidateEndpointRejectsInsecureSchemesCredentialsAndNonLoopbackHttp(string url)
    {
        Assert.False(AIEndpointPolicy.ValidateEndpoint(url, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void EnsureValidEndpointThrowsForRejectedUrl()
    {
        Assert.Throws<ArgumentException>(() => AIEndpointPolicy.EnsureValidEndpoint("http://example.com/v1"));
        Assert.Throws<ArgumentException>(() => AIEndpointPolicy.EnsureValidEndpoint("file:///C:/Windows/win.ini"));
    }

    // -------------------------------------------------------------------------
    // AIProtocol Request Payload Builders
    // -------------------------------------------------------------------------

    [Fact]
    public void BuildOpenAIChatRequestIncludesSystemHistoryToolsTemperatureAndStreaming()
    {
        var messages = new List<AIChatMessage>
        {
            MakeMessage("m1", AIRole.User, "List open issues"),
            MakeMessage("m2", AIRole.Assistant, "Checking GitHub."),
            MakeMessage("call_1", AIRole.Tool, "{\"count\":2}"),
        };
        var tools = new List<MCPToolDefinition>
        {
            new("github", "list_issues", "List repository issues", """{"type":"object","properties":{"repo":{"type":"string"}},"required":["repo"]}"""),
        };

        var json = AIProtocol.BuildOpenAIChatRequest(
            model: "gpt-4o",
            messages: messages,
            systemPrompt: "Be concise.",
            temperature: 0.3,
            stream: true,
            tools: tools,
            maxTokens: 1024);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("gpt-4o", root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.Equal(0.3, root.GetProperty("temperature").GetDouble(), 4);
        Assert.Equal(1024, root.GetProperty("max_tokens").GetInt32());

        var serializedMessages = root.GetProperty("messages");
        Assert.Equal(4, serializedMessages.GetArrayLength());
        Assert.Equal("system", serializedMessages[0].GetProperty("role").GetString());
        Assert.Equal("Be concise.", serializedMessages[0].GetProperty("content").GetString());
        Assert.Equal("user", serializedMessages[1].GetProperty("role").GetString());
        Assert.Equal("assistant", serializedMessages[2].GetProperty("role").GetString());
        Assert.Equal("tool", serializedMessages[3].GetProperty("role").GetString());
        Assert.Equal("call_1", serializedMessages[3].GetProperty("tool_call_id").GetString());

        var serializedTools = root.GetProperty("tools");
        Assert.Equal(1, serializedTools.GetArrayLength());
        var fn = serializedTools[0].GetProperty("function");
        Assert.Equal("github__list_issues", fn.GetProperty("name").GetString());
        Assert.Equal("List repository issues", fn.GetProperty("description").GetString());
        Assert.Equal("object", fn.GetProperty("parameters").GetProperty("type").GetString());
    }

    [Fact]
    public void BuildAnthropicMessagesRequestMovesSystemToTopLevelAndMapsToolResults()
    {
        var messages = new List<AIChatMessage>
        {
            MakeMessage("s1", AIRole.System, "Extra rule"),
            MakeMessage("u1", AIRole.User, "Read README"),
            MakeMessage("toolu_01", AIRole.Tool, "# Spotright"),
        };
        var tools = new List<MCPToolDefinition>
        {
            new("filesystem", "read_file", "Read a file", """{"type":"object","properties":{"path":{"type":"string"}}}"""),
        };

        var json = AIProtocol.BuildAnthropicMessagesRequest(
            model: "claude-sonnet-4-5",
            messages: messages,
            systemPrompt: "Primary system prompt",
            temperature: 0.4,
            stream: true,
            tools: tools,
            maxTokens: 2048);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("claude-sonnet-4-5", root.GetProperty("model").GetString());
        Assert.Equal(2048, root.GetProperty("max_tokens").GetInt32());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.Equal("Primary system prompt\n\nExtra rule", root.GetProperty("system").GetString());

        var msgs = root.GetProperty("messages");
        Assert.Equal(2, msgs.GetArrayLength());
        Assert.Equal("user", msgs[0].GetProperty("role").GetString());
        Assert.Equal("user", msgs[1].GetProperty("role").GetString());
        Assert.Equal("tool_result", msgs[1].GetProperty("content")[0].GetProperty("type").GetString());
        Assert.Equal("toolu_01", msgs[1].GetProperty("content")[0].GetProperty("tool_use_id").GetString());

        var toolEl = root.GetProperty("tools")[0];
        Assert.Equal("filesystem__read_file", toolEl.GetProperty("name").GetString());
        Assert.Equal("object", toolEl.GetProperty("input_schema").GetProperty("type").GetString());
    }

    [Fact]
    public void BuildGeminiGenerateRequestMapsRolesSystemInstructionToolsAndEndpointUrl()
    {
        var messages = new List<AIChatMessage>
        {
            MakeMessage("u1", AIRole.User, "Hi"),
            MakeMessage("a1", AIRole.Assistant, "Hello!"),
            MakeMessage("u2", AIRole.User, "Search files"),
        };
        var tools = new List<MCPToolDefinition>
        {
            new("filesystem", "search", "Search files", """{"type":"object","properties":{"glob":{"type":"string"}}}"""),
        };

        var json = AIProtocol.BuildGeminiGenerateRequest(
            messages: messages,
            systemPrompt: "Use tools carefully.",
            temperature: 0.2,
            tools: tools,
            maxOutputTokens: 512);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("Use tools carefully.", root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());

        var contents = root.GetProperty("contents");
        Assert.Equal(3, contents.GetArrayLength());
        Assert.Equal("user", contents[0].GetProperty("role").GetString());
        Assert.Equal("model", contents[1].GetProperty("role").GetString());
        Assert.Equal("user", contents[2].GetProperty("role").GetString());

        Assert.Equal(0.2, root.GetProperty("generationConfig").GetProperty("temperature").GetDouble(), 4);
        Assert.Equal(512, root.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32());

        var decl = root.GetProperty("tools")[0].GetProperty("functionDeclarations")[0];
        Assert.Equal("filesystem__search", decl.GetProperty("name").GetString());

        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse",
            AIProtocol.BuildGeminiEndpointUrl("https://generativelanguage.googleapis.com/v1beta/", "gemini-2.5-flash", stream: true));
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent",
            AIProtocol.BuildGeminiEndpointUrl("https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash", stream: false));
    }

    // -------------------------------------------------------------------------
    // AIStreamDecoder (OpenAI, Anthropic, Gemini, Ollama)
    // -------------------------------------------------------------------------

    [Fact]
    public void StreamDecoderParsesOpenAISseTextReasoningToolCallsCitationsUsageAndDone()
    {
        const string sse = """
            : keep-alive

            data: {"choices":[{"delta":{"reasoning_content":"Step 1. "},"finish_reason":null}]}

            data: {"choices":[{"delta":{"content":"Hello "},"finish_reason":null}]}

            data: {"choices":[{"delta":{"content":"Spotright!","annotations":[{"url_citation":{"title":"Spotright Docs","url":"https://spotright.dev/docs"}}]},"finish_reason":null}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_abc","function":{"name":"github__list","arguments":"{\"repo\":"}}]},"finish_reason":null}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"_issues","arguments":"\"spotright\"}"}}]},"finish_reason":null}]}

            data: {"choices":[{"delta":{},"finish_reason":"tool_calls"}]}

            data: {"usage":{"prompt_tokens":42,"completion_tokens":18},"choices":[]}

            data: [DONE]

            """;

        // Feed in small irregular chunks to verify line buffering across packet boundaries.
        var decoder = new AIStreamDecoder(AIProviderKind.OpenAI);
        var events = new List<AIStreamEvent>();
        for (var i = 0; i < sse.Length; i += 17)
        {
            var len = Math.Min(17, sse.Length - i);
            events.AddRange(decoder.FeedChunk(sse.Substring(i, len)));
        }
        events.AddRange(decoder.Complete());

        Assert.Equal("Step 1. ", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.ThinkingDelta).Select(e => e.Text)));
        Assert.Equal("Hello Spotright!", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.TextDelta).Select(e => e.Text)));

        var citation = Assert.Single(events, e => e.Kind == AIStreamEventKind.Citation);
        Assert.Equal("https://spotright.dev/docs", citation.CitationInfo!.Url);
        Assert.Equal("Spotright Docs", citation.CitationInfo.Title);

        var toolCall = Assert.Single(events, e => e.Kind == AIStreamEventKind.ToolCall);
        Assert.Equal("call_abc", toolCall.ToolCallRequest!.Id);
        Assert.Equal("github__list_issues", toolCall.ToolCallRequest.ToolName);
        Assert.Equal("""{"repo":"spotright"}""", toolCall.ToolCallRequest.ArgumentsJson);

        var usage = Assert.Single(events, e => e.Kind == AIStreamEventKind.Usage);
        Assert.Equal(42, usage.TokensIn);
        Assert.Equal(18, usage.TokensOut);

        var done = Assert.Single(events, e => e.Kind == AIStreamEventKind.Done);
        Assert.Equal("tool_calls", done.FinishReason);
    }

    [Fact]
    public void StreamDecoderParsesAnthropicSseThinkingTextToolUseUsageAndStop()
    {
        const string sse = """
            event: message_start
            data: {"type":"message_start","message":{"id":"msg_1","usage":{"input_tokens":120}}}

            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Analyzing request..."}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":0}

            event: content_block_start
            data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Here is the answer."}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":1}

            event: content_block_start
            data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_99","name":"filesystem__read_file","input":{}}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"path\":"}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"README.md\"}"}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":2}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":55}}

            event: message_stop
            data: {"type":"message_stop"}

            """;

        var events = AIStreamDecoder.DecodeAll(AIProviderKind.Anthropic, sse);

        Assert.Equal("Analyzing request...", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.ThinkingDelta).Select(e => e.Text)));
        Assert.Equal("Here is the answer.", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.TextDelta).Select(e => e.Text)));

        var toolCall = Assert.Single(events, e => e.Kind == AIStreamEventKind.ToolCall);
        Assert.Equal("toolu_99", toolCall.ToolCallRequest!.Id);
        Assert.Equal("filesystem__read_file", toolCall.ToolCallRequest.ToolName);
        Assert.Equal("""{"path":"README.md"}""", toolCall.ToolCallRequest.ArgumentsJson);

        var usage = Assert.Single(events, e => e.Kind == AIStreamEventKind.Usage);
        Assert.Equal(120, usage.TokensIn);
        Assert.Equal(55, usage.TokensOut);

        var done = Assert.Single(events, e => e.Kind == AIStreamEventKind.Done);
        Assert.Equal("tool_use", done.FinishReason);
    }

    [Fact]
    public void StreamDecoderParsesGeminiSseThinkingTextFunctionCallCitationsAndUsage()
    {
        const string sse = """
            data: {"candidates":[{"content":{"parts":[{"text":"Planning...","thought":true},{"text":"Result: "}]}}]}

            data: {"candidates":[{"content":{"parts":[{"text":"Done."},{"functionCall":{"name":"github__get_pr","args":{"number":7}}}]},"groundingMetadata":{"groundingChunks":[{"web":{"uri":"https://example.com/pr/7","title":"PR #7"}}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":80,"candidatesTokenCount":25}}

            """;

        var events = AIStreamDecoder.DecodeAll(AIProviderKind.Gemini, sse);

        Assert.Equal("Planning...", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.ThinkingDelta).Select(e => e.Text)));
        Assert.Equal("Result: Done.", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.TextDelta).Select(e => e.Text)));

        var call = Assert.Single(events, e => e.Kind == AIStreamEventKind.ToolCall);
        Assert.Equal("github__get_pr", call.ToolCallRequest!.ToolName);
        Assert.Contains("7", call.ToolCallRequest.ArgumentsJson, StringComparison.Ordinal);

        var citation = Assert.Single(events, e => e.Kind == AIStreamEventKind.Citation);
        Assert.Equal("https://example.com/pr/7", citation.CitationInfo!.Url);
        Assert.Equal("PR #7", citation.CitationInfo.Title);

        var usage = Assert.Single(events, e => e.Kind == AIStreamEventKind.Usage);
        Assert.Equal(80, usage.TokensIn);
        Assert.Equal(25, usage.TokensOut);

        var done = Assert.Single(events, e => e.Kind == AIStreamEventKind.Done);
        Assert.Equal("STOP", done.FinishReason);
    }

    [Fact]
    public void StreamDecoderParsesOllamaNdjsonThinkingContentUsageAndErrors()
    {
        const string ndjson = """
            {"model":"qwen3","message":{"role":"assistant","thinking":"Checking ","content":""},"done":false}
            {"model":"qwen3","message":{"role":"assistant","content":"Local "},"done":false}
            {"model":"qwen3","message":{"role":"assistant","content":"answer."},"done":true,"done_reason":"stop","prompt_eval_count":30,"eval_count":12}
            """;

        var events = AIStreamDecoder.DecodeAll(AIProviderKind.Ollama, ndjson);

        Assert.Equal("Checking ", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.ThinkingDelta).Select(e => e.Text)));
        Assert.Equal("Local answer.", string.Concat(events.Where(e => e.Kind == AIStreamEventKind.TextDelta).Select(e => e.Text)));

        var usage = Assert.Single(events, e => e.Kind == AIStreamEventKind.Usage);
        Assert.Equal(30, usage.TokensIn);
        Assert.Equal(12, usage.TokensOut);

        var done = Assert.Single(events, e => e.Kind == AIStreamEventKind.Done);
        Assert.Equal("stop", done.FinishReason);

        var errEvents = AIStreamDecoder.DecodeAll(AIProviderKind.Ollama, """{"error":"model not found"}""");
        var err = Assert.Single(errEvents, e => e.Kind == AIStreamEventKind.Error);
        Assert.Equal("model not found", err.ErrorMessage);
    }

    // -------------------------------------------------------------------------
    // AIThinkTagDecoder
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(13)]
    [InlineData(100)]
    public void ThinkTagDecoderSplitsThinkingAndVisibleIdenticallyAcrossAnyChunkSize(int chunkSize)
    {
        const string raw = "Intro <think>internal reasoning with <angle> brackets</think> Final answer.<THINK>second thought</THINK> End.";

        var decoder = new AIThinkTagDecoder();
        var thinking = new StringBuilder();
        var visible = new StringBuilder();

        for (var i = 0; i < raw.Length; i += chunkSize)
        {
            var chunk = raw.Substring(i, Math.Min(chunkSize, raw.Length - i));
            foreach (var delta in decoder.Feed(chunk))
            {
                if (delta.Kind == AIThinkSegmentKind.Thinking) thinking.Append(delta.Text);
                else visible.Append(delta.Text);
            }
        }

        foreach (var delta in decoder.Flush())
        {
            if (delta.Kind == AIThinkSegmentKind.Thinking) thinking.Append(delta.Text);
            else visible.Append(delta.Text);
        }

        Assert.False(decoder.IsInThinking);
        Assert.Equal("internal reasoning with <angle> bracketssecond thought", thinking.ToString());
        Assert.Equal("Intro  Final answer. End.", visible.ToString());
    }

    [Fact]
    public void ThinkTagDecoderPreservesFalsePositivePrefixesAndUnclosedFlush()
    {
        var decoder = new AIThinkTagDecoder();
        var visible = new StringBuilder();
        var thinking = new StringBuilder();

        void Collect(IReadOnlyList<AIThinkDelta> deltas)
        {
            foreach (var d in deltas)
            {
                if (d.Kind == AIThinkSegmentKind.Thinking) thinking.Append(d.Text);
                else visible.Append(d.Text);
            }
        }

        // "<thin" is a prefix of "<think>", then "g" breaks the prefix -> must emit verbatim as visible.
        Collect(decoder.Feed("a <thin"));
        Collect(decoder.Feed("g and <<think>deep</thi"));
        Assert.True(decoder.IsInThinking);
        Collect(decoder.Flush());

        Assert.Equal("a <thing and <", visible.ToString());
        Assert.Equal("deep</thi", thinking.ToString());
    }

    // -------------------------------------------------------------------------
    // AIChatStore (SQLite)
    // -------------------------------------------------------------------------

    [Fact]
    public void ChatStorePersistsSessionsMessagesSearchPresetsAndCascadesDeletes()
    {
        var dbPath = Path.Combine(_tempRoot, "ai-chat.db");
        var now = BaseTime;

        string sessionAId;
        string sessionBId;

        using (var store = new AIChatStore(dbPath, () => now))
        {
            var preset = store.SavePreset(new AIChatPreset(
                Id: "custom-reviewer",
                Name: "PR Reviewer",
                SystemPrompt: "Review diffs concisely.",
                Model: "claude-sonnet-4-5",
                Temperature: 0.25,
                WebSearchEnabled: false));
            Assert.Equal("custom-reviewer", preset.Id);

            // Upsert preset updates existing row.
            store.SavePreset(preset with { Temperature = 0.15, WebSearchEnabled = true });
            var reloadedPreset = store.GetPreset("custom-reviewer");
            Assert.NotNull(reloadedPreset);
            Assert.Equal(0.15, reloadedPreset!.Temperature, 4);
            Assert.True(reloadedPreset.WebSearchEnabled);
            Assert.Single(store.ListPresets());

            var sessionA = store.CreateSession("SQLite Migration Help", "gpt-4o", presetId: "custom-reviewer");
            sessionAId = sessionA.Id;

            now = now.AddMinutes(1);
            var sessionB = store.CreateSession("中文写作助手", "claude-sonnet-4-5");
            sessionBId = sessionB.Id;

            now = now.AddMinutes(1);
            store.AppendMessage(sessionAId, new AIChatMessage(
                Id: "msg-1",
                Role: AIRole.User,
                Content: "How do I enable WAL mode?",
                ThinkingContent: null,
                Citations: [],
                SuggestedReplies: [],
                Model: null,
                TokensIn: 0,
                TokensOut: 0,
                CreatedAtUtc: now));

            now = now.AddSeconds(5);
            store.AppendMessage(sessionAId, new AIChatMessage(
                Id: "msg-2",
                Role: AIRole.Assistant,
                Content: "Run PRAGMA journal_mode = WAL;",
                ThinkingContent: "Checking SQLite PRAGMA syntax.",
                Citations: [new AICitation(1, "SQLite WAL", "https://sqlite.org/wal.html", "Write-Ahead Logging")],
                SuggestedReplies: ["Show checkpointing options"],
                Model: "gpt-4o",
                TokensIn: 24,
                TokensOut: 19,
                CreatedAtUtc: now));

            // Session A should now be most recently updated.
            var listed = store.ListSessions();
            Assert.Equal(2, listed.Count);
            Assert.Equal(sessionAId, listed[0].Id);
            Assert.Equal(2, listed[0].Messages.Count);
            Assert.Equal(sessionBId, listed[1].Id);

            // Search by message body and by Chinese title.
            var walMatches = store.SearchSessions("PRAGMA WAL");
            Assert.Single(walMatches);
            Assert.Equal(sessionAId, walMatches[0].Id);

            var cjkMatches = store.SearchSessions("写作");
            Assert.Single(cjkMatches);
            Assert.Equal(sessionBId, cjkMatches[0].Id);
        }

        // Reopen from disk to confirm durability.
        using (var reopened = new AIChatStore(dbPath, () => now))
        {
            var loaded = reopened.GetSession(sessionAId);
            Assert.NotNull(loaded);
            Assert.Equal("custom-reviewer", loaded!.PresetId);
            Assert.Equal(2, loaded.Messages.Count);
            Assert.Equal("Checking SQLite PRAGMA syntax.", loaded.Messages[1].ThinkingContent);
            Assert.Single(loaded.Messages[1].Citations);
            Assert.Equal("https://sqlite.org/wal.html", loaded.Messages[1].Citations[0].Url);
            Assert.Equal(["Show checkpointing options"], loaded.Messages[1].SuggestedReplies);
            Assert.Equal(24, loaded.Messages[1].TokensIn);
            Assert.Equal(19, loaded.Messages[1].TokensOut);

            Assert.True(reopened.DeleteSession(sessionAId));
            Assert.Null(reopened.GetSession(sessionAId));
            Assert.False(reopened.DeleteSession(sessionAId));

            // Appending to a deleted session throws KeyNotFoundException.
            Assert.Throws<KeyNotFoundException>(() =>
                reopened.AppendMessage(sessionAId, MakeMessage("m3", AIRole.User, "orphan")));
        }
    }

    [Fact]
    public void ChatStoreRecordsAndAggregatesUsageSinceWindow()
    {
        var now = BaseTime;
        using var store = new AIChatStore(":memory:", () => now);

        // Older event before window.
        store.RecordUsage("openai", "gpt-4o", tokensIn: 500, tokensOut: 200, estimatedCostUsd: 0.05, timestampUtc: BaseTime.AddDays(-10));

        // Events inside window.
        store.RecordUsage("openai", "gpt-4o", tokensIn: 100, tokensOut: 50, estimatedCostUsd: 0.01, timestampUtc: BaseTime.AddHours(-2));
        store.RecordUsage("openai", "gpt-4o", tokensIn: 250, tokensOut: 150, estimatedCostUsd: 0.025, timestampUtc: BaseTime.AddHours(-1));
        store.RecordUsage("anthropic", "claude-sonnet-4-5", tokensIn: 400, tokensOut: 300, estimatedCostUsd: 0.04, timestampUtc: BaseTime);

        var summary = store.GetUsageSummary(BaseTime.AddDays(-1));
        Assert.Equal(3, summary.TotalRequests);
        Assert.Equal(750, summary.TotalTokensIn);
        Assert.Equal(500, summary.TotalTokensOut);
        Assert.Equal(1250, summary.TotalTokens);
        Assert.Equal(0.075, summary.TotalEstimatedCostUsd, 6);

        Assert.Equal(2, summary.ByModel.Count);
        Assert.Equal("anthropic", summary.ByModel[0].ProviderId);
        Assert.Equal(1, summary.ByModel[0].RequestCount);
        Assert.Equal(700, summary.ByModel[0].TotalTokens);

        Assert.Equal("openai", summary.ByModel[1].ProviderId);
        Assert.Equal(2, summary.ByModel[1].RequestCount);
        Assert.Equal(350, summary.ByModel[1].TokensIn);
        Assert.Equal(200, summary.ByModel[1].TokensOut);
    }

    private static AIChatMessage MakeMessage(string id, AIRole role, string content) =>
        new(
            Id: id,
            Role: role,
            Content: content,
            ThinkingContent: null,
            Citations: [],
            SuggestedReplies: [],
            Model: null,
            TokensIn: 0,
            TokensOut: 0,
            CreatedAtUtc: BaseTime);
}
