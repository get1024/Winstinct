using Winstinct.Core.Dictation;

namespace Winstinct.Core.Tests.Dictation;

public class DictationTests : IDisposable
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 28, 14, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public DictationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-dictation-tests-{Guid.NewGuid():N}");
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

    // MARK: - Catalog & Models

    [Fact]
    public void CatalogIncludesWindowsSpeechWhisperOnnxTiersAndParakeetOnnx()
    {
        var all = DictationCatalog.All;
        Assert.Equal(5, all.Count);
        Assert.Equal(all.Count, all.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var win = DictationCatalog.FindById("WINDOWS-SPEECH");
        Assert.NotNull(win);
        Assert.Equal(DictationEngineKind.WindowsSpeech, win.Engine);
        Assert.Equal(0, win.SizeMb);
        Assert.Null(win.DownloadUrl);
        Assert.False(win.RequiresDownload);
        Assert.NotEmpty(win.Languages);

        var whisperModels = DictationCatalog.ByEngine(DictationEngineKind.WhisperOnnx);
        Assert.Equal(3, whisperModels.Count);
        Assert.Contains(whisperModels, m => m.Id.Contains("tiny", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(whisperModels, m => m.Id.Contains("base", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(whisperModels, m => m.Id.Contains("small", StringComparison.OrdinalIgnoreCase));
        Assert.True(whisperModels[0].SizeMb < whisperModels[1].SizeMb && whisperModels[1].SizeMb < whisperModels[2].SizeMb);

        var parakeetModels = DictationCatalog.ByEngine(DictationEngineKind.ParakeetOnnx);
        var parakeet = Assert.Single(parakeetModels);
        Assert.True(parakeet.SizeMb > 0);
        Assert.True(parakeet.RequiresDownload);
        Assert.StartsWith("https://", parakeet.DownloadUrl, StringComparison.Ordinal);

        Assert.Null(DictationCatalog.FindById("nonexistent-model"));
        Assert.NotEmpty(DictationCatalog.Search("whisper"));
        Assert.Contains(DictationCatalog.Search("parakeet"), m => m.Engine == DictationEngineKind.ParakeetOnnx);

        // Verify trigger mode and destination enum contracts.
        Assert.Equal(2, Enum.GetValues<DictationTriggerMode>().Length);
        Assert.Equal(3, Enum.GetValues<DictationDestination>().Length);
        Assert.Equal(3, Enum.GetValues<DictationEngineKind>().Length);
    }

    // MARK: - 21-Band Audio Spectrum Analyzer & VAD

    [Fact]
    public void SpectrumBandCentersAreLogarithmicallySpacedFrom85HzTo7000Hz()
    {
        var centers = AudioSpectrumAnalyzer.BandCenterFrequenciesHz;
        Assert.Equal(21, centers.Length);
        Assert.Equal(85.0, centers[0], precision: 6);
        Assert.Equal(7000.0, centers[^1], precision: 6);

        var expectedRatio = Math.Pow(7000.0 / 85.0, 1.0 / 20.0);
        for (var i = 1; i < centers.Length; i++)
        {
            Assert.True(centers[i] > centers[i - 1]);
            var actualRatio = centers[i] / centers[i - 1];
            Assert.InRange(actualRatio, expectedRatio - 1e-6, expectedRatio + 1e-6);
        }
    }

    [Fact]
    public void SpectrumSilenceAndNonFiniteSamplesProduceSafeZeroOutputAndNoSpeech()
    {
        var emptyBands = AudioSpectrumAnalyzer.Compute21Bands(ReadOnlySpan<float>.Empty);
        Assert.Equal(21, emptyBands.Length);
        Assert.All(emptyBands, b => Assert.Equal(0.0, b));
        Assert.Equal(0.0, AudioSpectrumAnalyzer.ComputeRms(ReadOnlySpan<float>.Empty));
        Assert.False(AudioSpectrumAnalyzer.IsSpeech(ReadOnlySpan<float>.Empty, 0.01));

        var silence = new float[1600];
        var silenceBands = AudioSpectrumAnalyzer.Compute21Bands(silence);
        Assert.Equal(21, silenceBands.Length);
        Assert.All(silenceBands, b => Assert.Equal(0.0, b));
        Assert.Equal(0.0, AudioSpectrumAnalyzer.ComputeRms(silence));
        Assert.False(AudioSpectrumAnalyzer.IsSpeech(silence, 0.0));

        var corrupt = new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f };
        var corruptBands = AudioSpectrumAnalyzer.Compute21Bands(corrupt);
        Assert.All(corruptBands, b => Assert.True(double.IsFinite(b) && b is >= 0.0 and <= 1.0));
        Assert.Equal(0.0, AudioSpectrumAnalyzer.ComputeRms(corrupt));
    }

    [Theory]
    [InlineData(110.0)]
    [InlineData(440.0)]
    [InlineData(1200.0)]
    [InlineData(3000.0)]
    [InlineData(5600.0)]
    public void SpectrumLocalizesPureSineWaveToExpectedLogarithmicBand(double frequencyHz)
    {
        var pcm = GenerateSineWave(frequencyHz, durationMs: 120, amplitude: 0.5f);
        var bands = AudioSpectrumAnalyzer.Compute21Bands(pcm);

        Assert.Equal(21, bands.Length);
        Assert.All(bands, b => Assert.InRange(b, 0.0, 1.0));

        var expectedBand = NearestBandIndex(frequencyHz);
        var peakBand = ArgMax(bands);

        Assert.InRange(Math.Abs(peakBand - expectedBand), 0, 1);
        Assert.True(bands[peakBand] > 0.75, $"Expected strong peak at {frequencyHz}Hz (band {peakBand}), got {bands[peakBand]:F3}");

        // Distant bands should stay quiet.
        var distantBand = expectedBand < 10 ? 20 : 0;
        Assert.True(bands[distantBand] < 0.25, $"Expected quiet distant band {distantBand} for {frequencyHz}Hz, got {bands[distantBand]:F3}");
    }

    [Fact]
    public void SpectrumSmoothingBlendsPreviousAndCurrentFramesAccurately()
    {
        var tone = GenerateSineWave(880.0, durationMs: 100, amplitude: 0.6f);
        var raw = AudioSpectrumAnalyzer.Compute21Bands(tone, previousSmoothed: null, smoothing: 0.55);

        var prev = new double[21];
        Array.Fill(prev, 0.2);

        var blended = AudioSpectrumAnalyzer.Compute21Bands(tone, previousSmoothed: prev, smoothing: 0.55);
        for (var i = 0; i < 21; i++)
        {
            var expected = 0.55 * 0.2 + 0.45 * raw[i];
            Assert.Equal(expected, blended[i], precision: 6);
        }

        // Smoothing = 0 ignores previous; smoothing = 1 preserves previous.
        var unsmoothed = AudioSpectrumAnalyzer.Compute21Bands(tone, previousSmoothed: prev, smoothing: 0.0);
        var frozen = AudioSpectrumAnalyzer.Compute21Bands(tone, previousSmoothed: prev, smoothing: 1.0);
        for (var i = 0; i < 21; i++)
        {
            Assert.Equal(raw[i], unsmoothed[i], precision: 6);
            Assert.Equal(0.2, frozen[i], precision: 6);
        }

        // Silence decays smoothly when previous values are supplied.
        var decayed = AudioSpectrumAnalyzer.Compute21Bands(new float[512], previousSmoothed: raw, smoothing: 0.55);
        for (var i = 0; i < 21; i++)
        {
            Assert.Equal(0.55 * raw[i], decayed[i], precision: 6);
        }
    }

    [Fact]
    public void RmsAndVadAccuratelyDistinguishQuietNoiseFromSpeech()
    {
        var loudSine = GenerateSineWave(300.0, durationMs: 100, amplitude: 0.2f);
        var rms = AudioSpectrumAnalyzer.ComputeRms(loudSine);
        Assert.InRange(rms, (0.2 / Math.Sqrt(2.0)) - 0.005, (0.2 / Math.Sqrt(2.0)) + 0.005);

        Assert.True(AudioSpectrumAnalyzer.IsSpeech(loudSine, threshold: 0.05));
        Assert.False(AudioSpectrumAnalyzer.IsSpeech(loudSine, threshold: 0.2));

        var quietFloor = GenerateSineWave(300.0, durationMs: 100, amplitude: 0.005f);
        Assert.False(AudioSpectrumAnalyzer.IsSpeech(quietFloor, threshold: 0.015));

        // Large multi-window buffer (>4096 samples) still detects energy peaks.
        var longTone = GenerateSineWave(1500.0, durationMs: 600, amplitude: 0.5f);
        var bands = AudioSpectrumAnalyzer.Compute21Bands(longTone);
        var peakBand = ArgMax(bands);
        Assert.InRange(Math.Abs(peakBand - NearestBandIndex(1500.0)), 0, 1);
        Assert.True(bands[peakBand] > 0.75);
    }

    // MARK: - Silence-Boundary Chunker

    [Fact]
    public void SilenceSplitStateEmitsOnConfiguredTrailingSilenceAndIgnoresLeadingSilence()
    {
        var chunker = new SilenceSplitState(
            sampleRateHz: 16_000,
            speechThreshold: 0.02,
            trailingSilenceMs: 600,
            maxChunkMs: 15_000,
            overlapMs: 500);

        // Leading silence is ignored and does not accumulate in memory.
        var leadingSilence = new float[16_000]; // 1s
        Assert.Empty(chunker.Push(leadingSilence));
        Assert.Equal(0, chunker.BufferedSampleCount);
        Assert.False(chunker.HasActiveSpeech);

        // 500ms of speech stays buffered.
        var speech = GenerateSineWave(400.0, durationMs: 500, amplitude: 0.25f);
        Assert.Empty(chunker.Push(speech));
        Assert.True(chunker.HasActiveSpeech);
        Assert.Equal(8_000, chunker.BufferedSampleCount);

        // 400ms trailing silence is below 600ms threshold — still buffered.
        Assert.Empty(chunker.Push(new float[6_400]));
        Assert.Equal(14_400, chunker.BufferedSampleCount);

        // Another 200ms reaches 600ms trailing silence -> emits complete chunk and resets.
        var emitted = chunker.Push(new float[3_200]);
        var chunk = Assert.Single(emitted);
        Assert.Equal(17_600, chunk.Length); // 500ms speech + 600ms silence
        Assert.Equal(0, chunker.BufferedSampleCount);
        Assert.False(chunker.HasActiveSpeech);
    }

    [Fact]
    public void SilenceSplitStateSplitsContinuousSpeechAtMaxLengthWithExactOverlap()
    {
        var chunker = new SilenceSplitState(
            sampleRateHz: 16_000,
            speechThreshold: 0.02,
            trailingSilenceMs: 600,
            maxChunkMs: 1_000, // 16,000 samples
            overlapMs: 200);   //  3,200 samples

        // Create 2.2s of distinguishable continuous speech (linearly tagged phase/amplitude).
        var continuous = GenerateSineWave(350.0, durationMs: 2_200, amplitude: 0.3f);
        var chunks = chunker.Push(continuous);

        // Expect chunk 1 at [0..16000], chunk 2 at [12800..28800], leaving [25600..35200] (9600 samples) buffered.
        Assert.Equal(2, chunks.Count);
        Assert.Equal(16_000, chunks[0].Length);
        Assert.Equal(16_000, chunks[1].Length);

        // Exact 200ms (3200 samples) overlap between end of chunk 1 and start of chunk 2!
        for (var i = 0; i < 3_200; i++)
        {
            Assert.Equal(chunks[0][12_800 + i], chunks[1][i]);
        }

        // Flush emits remaining 600ms (overlap 3200 + fresh 6400 = 9600 samples).
        var tail = chunker.Flush();
        Assert.NotNull(tail);
        Assert.Equal(9_600, tail.Length);
        for (var i = 0; i < 3_200; i++)
        {
            Assert.Equal(chunks[1][12_800 + i], tail[i]);
        }
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void SilenceSplitStateDoesNotEmitDuplicateOverlapOnlyChunkWhenSilenceImmediatelyFollowsMaxSplit()
    {
        var chunker = new SilenceSplitState(
            sampleRateHz: 16_000,
            speechThreshold: 0.02,
            trailingSilenceMs: 600,
            maxChunkMs: 1_000,
            overlapMs: 200);

        var exactMaxSpeech = GenerateSineWave(500.0, durationMs: 1_000, amplitude: 0.3f);
        var emitted = chunker.Push(exactMaxSpeech);
        Assert.Single(emitted);

        // Immediately followed by 600ms silence — no fresh speech arrived, so nothing duplicate should emit.
        var afterSilence = chunker.Push(new float[9_600]);
        Assert.Empty(afterSilence);
        Assert.False(chunker.HasActiveSpeech);
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void SilenceSplitStateRejectsInvalidConfiguration()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SilenceSplitState(sampleRateHz: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SilenceSplitState(trailingSilenceMs: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SilenceSplitState(maxChunkMs: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SilenceSplitState(maxChunkMs: 1000, overlapMs: 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SilenceSplitState(maxChunkMs: 1000, overlapMs: -1));
    }

    // MARK: - Transcript Merger (EN + CJK + Mixed)

    [Theory]
    [InlineData("", "Hello world", "Hello world")]
    [InlineData("Hello world", "", "Hello world")]
    [InlineData("The quick brown fox", "brown fox jumps over the lazy dog", "The quick brown fox jumps over the lazy dog")]
    [InlineData("Hello world, how are you", "HOW ARE YOU doing today?", "Hello world, how are you doing today?")]
    [InlineData("We went to the park.", "The park was sunny.", "We went to the park was sunny.")]
    [InlineData("Hello world", "world, nice to meet you", "Hello world, nice to meet you")]
    [InlineData("Hello world.", "world", "Hello world.")]
    [InlineData("Hello world.", "How are you?", "Hello world. How are you?")]
    [InlineData("今天天气真不错我们去公园", "去公园散步吧", "今天天气真不错我们去公园散步吧")]
    [InlineData("今天天气真好。", "真好，我们走吧", "今天天气真好，我们走吧")]
    [InlineData("你好世界", "欢迎使用", "你好世界欢迎使用")]
    [InlineData("今天测试 Winstinct 语音", "winstinct 语音识别功能", "今天测试 Winstinct 语音识别功能")]
    [InlineData("a b a b", "a b c", "a b a b c")]
    public void TranscriptMergerDeduplicatesEnglishCjkAndMixedBoundaryOverlaps(
        string existing,
        string incoming,
        string expected)
    {
        var merged = TranscriptMerger.Merge(existing, incoming);
        Assert.Equal(expected, merged);
    }

    // MARK: - Contextual Capitalization

    [Theory]
    [InlineData("hello world", null, true, "Hello world")]
    [InlineData("hello world", '.', true, " Hello world")]
    [InlineData("hello world", '!', true, " Hello world")]
    [InlineData("hello world", '?', true, " Hello world")]
    [InlineData("hello world", '\n', true, "Hello world")]
    [InlineData("Hello world", ' ', true, "hello world")]
    [InlineData("Hello world", 'a', true, " hello world")]
    [InlineData("Hello world", ',', true, " hello world")]
    [InlineData("API latency improved", ' ', true, "API latency improved")]
    [InlineData("I'm ready to ship", ' ', true, "I'm ready to ship")]
    [InlineData("I agree", 'a', true, " I agree")]
    [InlineData("Hello world", ' ', false, "Hello world")]
    [InlineData("Hello world", 'a', false, " Hello world")]
    [InlineData("世界", '好', true, "世界")]
    [InlineData("hello", '。', true, "Hello")]
    [InlineData("Hello", '(', true, "hello")]
    [InlineData("   ", null, true, "")]
    public void ContextualCapitalizationAdaptsCaseAndSpacingCleanly(
        string input,
        char? precedingChar,
        bool adaptCapitalization,
        string expected)
    {
        var result = ContextualCapitalization.Format(input, precedingChar, adaptCapitalization);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void ContextualCapitalizationFormatWithContextHandlesPunctuationPlusTrailingSpace()
    {
        Assert.Equal("Hello world", ContextualCapitalization.FormatWithContext("hello world", "First sentence. ", true));
        Assert.Equal("Hello world", ContextualCapitalization.FormatWithContext("hello world", "Wow! ", true));
        Assert.Equal("Hello world", ContextualCapitalization.FormatWithContext("hello world", "Really? ", true));
        Assert.Equal("hello world", ContextualCapitalization.FormatWithContext("Hello world", "Continuing ", true));
        Assert.Equal(" hello world", ContextualCapitalization.FormatWithContext("Hello world", "Continuing", true));
        Assert.Equal("Hello world", ContextualCapitalization.FormatWithContext("hello world", "", true));
    }

    // MARK: - Crash-Safe Volume Ledger

    [Fact]
    public void VolumeLedgerPersistsAndRecoversPreDuckVolumeAcrossSimulatedCrash()
    {
        var ledgerPath = Path.Combine(_tempRoot, "state", "dictation-volume.json");
        var session1 = new DictationVolumeLedger(ledgerPath, () => FixedTime);

        Assert.False(session1.HasPendingRestore);
        Assert.False(session1.TryGetPendingRestore(out _, out _));

        // Session 1 saves pre-ducking volume and crashes without calling Clear().
        session1.SavePreDuckVolume(0.72, wasMuted: false);
        Assert.True(File.Exists(ledgerPath));
        Assert.True(session1.HasPendingRestore);

        // Session 2 starts fresh after crash and recovers exact pre-ducking state.
        var session2 = new DictationVolumeLedger(ledgerPath, () => FixedTime.AddMinutes(5));
        Assert.True(session2.TryGetPendingRestore(out var level, out var wasMuted));
        Assert.Equal(0.72, level, precision: 6);
        Assert.False(wasMuted);

        // After restoring system audio, Session 2 clears the ledger.
        session2.Clear();
        Assert.False(session2.HasPendingRestore);
        Assert.False(session2.TryGetPendingRestore(out _, out _));

        // Session 3 sees a clean state.
        var session3 = new DictationVolumeLedger(ledgerPath, () => FixedTime.AddMinutes(10));
        Assert.False(session3.TryGetPendingRestore(out _, out _));
    }

    [Fact]
    public void VolumeLedgerPreservesMuteFlagClampsLevelsAndHandlesCorruptJson()
    {
        var ledgerPath = Path.Combine(_tempRoot, "corrupt-ledger.json");
        File.WriteAllText(ledgerPath, "{ broken json !!!");

        var ledger = new DictationVolumeLedger(ledgerPath, () => FixedTime);
        Assert.False(ledger.TryGetPendingRestore(out _, out _));

        // Clamps > 1.0 to 1.0 and preserves wasMuted = true.
        ledger.SavePreDuckVolume(1.75, wasMuted: true);
        Assert.True(ledger.TryGetPendingRestore(out var levelHigh, out var mutedHigh));
        Assert.Equal(1.0, levelHigh, precision: 6);
        Assert.True(mutedHigh);

        // Clamps NaN to 0.0.
        ledger.SavePreDuckVolume(double.NaN, wasMuted: false);
        Assert.True(ledger.TryGetPendingRestore(out var levelNan, out var mutedNan));
        Assert.Equal(0.0, levelNan, precision: 6);
        Assert.False(mutedNan);
    }

    // MARK: - Helpers

    private static float[] GenerateSineWave(double frequencyHz, int durationMs, float amplitude)
    {
        var sampleCount = (int)Math.Round(AudioSpectrumAnalyzer.SampleRateHz * (durationMs / 1000.0));
        var buffer = new float[sampleCount];
        var phaseStep = 2.0 * Math.PI * frequencyHz / AudioSpectrumAnalyzer.SampleRateHz;
        for (var i = 0; i < sampleCount; i++)
        {
            buffer[i] = (float)(amplitude * Math.Sin(phaseStep * i));
        }
        return buffer;
    }

    private static int NearestBandIndex(double frequencyHz)
    {
        var centers = AudioSpectrumAnalyzer.BandCenterFrequenciesHz;
        var bestIdx = 0;
        var bestDist = double.MaxValue;
        for (var i = 0; i < centers.Length; i++)
        {
            var dist = Math.Abs(Math.Log(centers[i]) - Math.Log(frequencyHz));
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private static int ArgMax(double[] values)
    {
        var best = 0;
        for (var i = 1; i < values.Length; i++)
        {
            if (values[i] > values[best]) best = i;
        }
        return best;
    }
}
