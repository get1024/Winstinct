namespace Winstinct.Core.Dictation;

/// <summary>
/// Pure 21-band logarithmic voice spectrum analyzer (85 Hz–7000 Hz at 16 kHz mono float32 PCM)
/// and RMS voice activity detector (VAD) for Winstinct dictation.
/// </summary>
public static class AudioSpectrumAnalyzer
{
    /// <summary>Expected mono PCM sample rate in Hz.</summary>
    public const int SampleRateHz = 16_000;

    /// <summary>Number of logarithmically spaced frequency bars returned by <see cref="Compute21Bands"/>.</summary>
    public const int BandCount = 21;

    /// <summary>Lowest voice band center frequency in Hz.</summary>
    public const double MinFrequencyHz = 85.0;

    /// <summary>Highest voice band center frequency in Hz (below 8 kHz Nyquist).</summary>
    public const double MaxFrequencyHz = 7_000.0;

    /// <summary>Default exponential smoothing retention factor.</summary>
    public const double DefaultSmoothing = 0.55;

    /// <summary>Default RMS amplitude threshold for voice activity detection.</summary>
    public const double DefaultSpeechThreshold = 0.015;

    private const double MinDecibels = -60.0;
    private const double MaxDecibels = 0.0;
    private const int MinFftSize = 2048;
    private const int MaxWindowSamples = 4096;

    private static readonly double[] BandCenters = BuildBandCenters();
    private static readonly (double LowHz, double HighHz)[] BandEdges = BuildBandEdges(BandCenters);

    /// <summary>The 21 logarithmically spaced voice band center frequencies from 85 Hz to 7000 Hz.</summary>
    public static ReadOnlySpan<double> BandCenterFrequenciesHz => BandCenters;

    /// <summary>
    /// Computes 21 normalized <c>[0, 1]</c> bar heights across logarithmically spaced voice bands (85 Hz–7000 Hz)
    /// from 16 kHz mono float32 PCM samples using Hann-windowed DFT/Goertzel spectral analysis.
    /// </summary>
    public static double[] Compute21Bands(
        ReadOnlySpan<float> samples,
        double[]? previousSmoothed = null,
        double smoothing = DefaultSmoothing)
    {
        var raw = new double[BandCount];

        if (!samples.IsEmpty)
        {
            var bandAmplitudes = new double[BandCount];

            // Process large buffers in bounded windows so peaks anywhere in the span are captured in O(N log W).
            if (samples.Length <= MaxWindowSamples)
            {
                AccumulateWindowBandAmplitudes(samples, bandAmplitudes);
            }
            else
            {
                var step = MaxWindowSamples / 2;
                for (var offset = 0; offset < samples.Length; offset += step)
                {
                    var len = Math.Min(MaxWindowSamples, samples.Length - offset);
                    if (len < 64 && offset > 0) break;
                    AccumulateWindowBandAmplitudes(samples.Slice(offset, len), bandAmplitudes);
                    if (offset + len >= samples.Length) break;
                }
            }

            for (var b = 0; b < BandCount; b++)
            {
                raw[b] = AmplitudeToNormalizedBar(bandAmplitudes[b]);
            }
        }

        if (previousSmoothed is null || previousSmoothed.Length < BandCount)
        {
            return raw;
        }

        var alpha = double.IsFinite(smoothing) ? Math.Clamp(smoothing, 0.0, 1.0) : DefaultSmoothing;
        var oneMinusAlpha = 1.0 - alpha;
        var smoothed = new double[BandCount];
        for (var b = 0; b < BandCount; b++)
        {
            var prev = double.IsFinite(previousSmoothed[b]) ? Math.Clamp(previousSmoothed[b], 0.0, 1.0) : 0.0;
            smoothed[b] = Math.Clamp(alpha * prev + oneMinusAlpha * raw[b], 0.0, 1.0);
        }

        return smoothed;
    }

    /// <summary>Computes the root-mean-square (RMS) energy of a float32 PCM sample span.</summary>
    public static double ComputeRms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0.0;

        double sumSquares = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            if (!float.IsFinite(s)) continue;
            var d = (double)s;
            sumSquares += d * d;
        }

        return Math.Sqrt(sumSquares / samples.Length);
    }

    /// <summary>Returns true when the span's RMS energy meets or exceeds <paramref name="threshold"/>.</summary>
    public static bool IsSpeech(ReadOnlySpan<float> samples, double threshold = DefaultSpeechThreshold)
    {
        if (samples.IsEmpty) return false;
        var effectiveThreshold = double.IsFinite(threshold) ? Math.Max(0.0, threshold) : DefaultSpeechThreshold;
        var rms = ComputeRms(samples);
        return rms > 0.0 && rms >= effectiveThreshold;
    }

    /// <summary>
    /// Computes the normalized single-frequency amplitude of <paramref name="samples"/> at
    /// <paramref name="frequencyHz"/> using a Hann-windowed Goertzel filter.
    /// </summary>
    public static double ComputeGoertzelAmplitude(
        ReadOnlySpan<float> samples,
        double frequencyHz,
        int sampleRateHz = SampleRateHz)
    {
        if (samples.IsEmpty || frequencyHz <= 0.0 || sampleRateHz <= 0) return 0.0;

        var n = samples.Length;
        var mean = ComputeMean(samples);
        var omega = 2.0 * Math.PI * frequencyHz / sampleRateHz;
        var coeff = 2.0 * Math.Cos(omega);

        double s1 = 0.0;
        double s2 = 0.0;
        double windowSum = 0.0;

        for (var i = 0; i < n; i++)
        {
            var raw = samples[i];
            var x = float.IsFinite(raw) ? raw - mean : 0.0;
            var w = n > 1 ? 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1))) : 1.0;
            windowSum += w;
            var s0 = x * w + coeff * s1 - s2;
            s2 = s1;
            s1 = s0;
        }

        if (windowSum <= 0.0) return 0.0;

        var power = s1 * s1 + s2 * s2 - coeff * s1 * s2;
        if (power <= 0.0) return 0.0;
        return 2.0 * Math.Sqrt(power) / windowSum;
    }

    private static void AccumulateWindowBandAmplitudes(ReadOnlySpan<float> windowSamples, double[] bandAmplitudes)
    {
        var n = windowSamples.Length;
        if (n == 0) return;

        var fftSize = NextPowerOfTwo(Math.Max(n, MinFftSize));
        var re = new double[fftSize];
        var im = new double[fftSize];

        var mean = ComputeMean(windowSamples);
        double windowSum = 0.0;

        for (var i = 0; i < n; i++)
        {
            var raw = windowSamples[i];
            var centered = float.IsFinite(raw) ? raw - mean : 0.0;
            var w = n > 1 ? 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1))) : 1.0;
            re[i] = centered * w;
            windowSum += w;
        }

        if (windowSum <= 0.0) return;

        // Evaluate exact Goertzel magnitude at each band center so narrow low-frequency bands have zero scalloping loss.
        var scale = 2.0 / windowSum;
        for (var b = 0; b < BandCount; b++)
        {
            var centerAmp = EvaluateGoertzelOnPreWindowed(re.AsSpan(0, n), BandCenters[b], SampleRateHz) * scale;
            if (centerAmp > bandAmplitudes[b]) bandAmplitudes[b] = centerAmp;
        }

        // Also run radix-2 FFT so frequencies anywhere between band centers are captured without blind spots.
        ComputeRadix2Fft(re, im);

        var binWidthHz = (double)SampleRateHz / fftSize;
        var nyquistBin = fftSize / 2;

        for (var b = 0; b < BandCount; b++)
        {
            var (lowHz, highHz) = BandEdges[b];
            var startBin = Math.Max(1, (int)Math.Floor(lowHz / binWidthHz));
            var endBin = Math.Min(nyquistBin, (int)Math.Ceiling(highHz / binWidthHz));

            var peak = bandAmplitudes[b];
            for (var k = startBin; k <= endBin; k++)
            {
                var mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) * scale;
                if (mag > peak) peak = mag;
            }
            bandAmplitudes[b] = peak;
        }
    }

    private static double EvaluateGoertzelOnPreWindowed(ReadOnlySpan<double> windowed, double frequencyHz, int sampleRateHz)
    {
        var omega = 2.0 * Math.PI * frequencyHz / sampleRateHz;
        var coeff = 2.0 * Math.Cos(omega);
        double s1 = 0.0;
        double s2 = 0.0;

        for (var i = 0; i < windowed.Length; i++)
        {
            var s0 = windowed[i] + coeff * s1 - s2;
            s2 = s1;
            s1 = s0;
        }

        var power = s1 * s1 + s2 * s2 - coeff * s1 * s2;
        return power > 0.0 ? Math.Sqrt(power) : 0.0;
    }

    private static void ComputeRadix2Fft(double[] re, double[] im)
    {
        var n = re.Length;

        // Bit-reversal permutation.
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }
            j ^= bit;

            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        // Iterative Cooley-Tukey butterflies.
        for (var len = 2; len <= n; len <<= 1)
        {
            var halfLen = len >> 1;
            var angle = -2.0 * Math.PI / len;
            var wStepRe = Math.Cos(angle);
            var wStepIm = Math.Sin(angle);

            for (var i = 0; i < n; i += len)
            {
                var wRe = 1.0;
                var wIm = 0.0;
                for (var j = 0; j < halfLen; j++)
                {
                    var evenIdx = i + j;
                    var oddIdx = evenIdx + halfLen;

                    var tRe = wRe * re[oddIdx] - wIm * im[oddIdx];
                    var tIm = wRe * im[oddIdx] + wIm * re[oddIdx];

                    re[oddIdx] = re[evenIdx] - tRe;
                    im[oddIdx] = im[evenIdx] - tIm;
                    re[evenIdx] += tRe;
                    im[evenIdx] += tIm;

                    var nextWRe = wRe * wStepRe - wIm * wStepIm;
                    wIm = wRe * wStepIm + wIm * wStepRe;
                    wRe = nextWRe;
                }
            }
        }
    }

    private static double ComputeMean(ReadOnlySpan<float> samples)
    {
        double sum = 0.0;
        var count = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            if (!float.IsFinite(s)) continue;
            sum += s;
            count++;
        }
        return count > 0 ? sum / count : 0.0;
    }

    private static double AmplitudeToNormalizedBar(double amplitude)
    {
        if (!double.IsFinite(amplitude) || amplitude <= 1e-6) return 0.0;
        var db = 20.0 * Math.Log10(amplitude);
        return Math.Clamp((db - MinDecibels) / (MaxDecibels - MinDecibels), 0.0, 1.0);
    }

    private static int NextPowerOfTwo(int value)
    {
        var power = 1;
        while (power < value && power < (1 << 20))
        {
            power <<= 1;
        }
        return power;
    }

    private static double[] BuildBandCenters()
    {
        var centers = new double[BandCount];
        var ratio = MaxFrequencyHz / MinFrequencyHz;
        for (var i = 0; i < BandCount; i++)
        {
            centers[i] = MinFrequencyHz * Math.Pow(ratio, i / (double)(BandCount - 1));
        }
        return centers;
    }

    private static (double LowHz, double HighHz)[] BuildBandEdges(double[] centers)
    {
        var edges = new (double LowHz, double HighHz)[centers.Length];
        var stepFactor = Math.Pow(MaxFrequencyHz / MinFrequencyHz, 1.0 / (centers.Length - 1));
        var halfFactor = Math.Sqrt(stepFactor);

        for (var i = 0; i < centers.Length; i++)
        {
            var low = i == 0 ? centers[0] / halfFactor : Math.Sqrt(centers[i - 1] * centers[i]);
            var high = i == centers.Length - 1 ? centers[^1] * halfFactor : Math.Sqrt(centers[i] * centers[i + 1]);
            edges[i] = (low, Math.Min(high, SampleRateHz * 0.5 - 1.0));
        }

        return edges;
    }
}
