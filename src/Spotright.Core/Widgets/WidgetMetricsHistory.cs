namespace Spotright.Core.Widgets;

/// <summary>
/// Fixed-capacity circular metric buffer (61 samples by default, covering 60 one-second intervals)
/// for crisp dashboard sparkline rendering with O(1) push and deterministic normalization.
/// </summary>
public sealed class RollingMetricBuffer
{
    public const int DefaultCapacity = 61;

    private readonly double[] _ring;
    private int _head;
    private int _count;

    public int Capacity => _ring.Length;
    public int Count => _count;
    public bool IsEmpty => _count == 0;

    /// <summary>Most recently pushed sample, or <c>0.0</c> when empty.</summary>
    public double Latest
    {
        get
        {
            if (_count == 0)
            {
                return 0.0;
            }

            var lastIndex = (_head - 1 + _ring.Length) % _ring.Length;
            return _ring[lastIndex];
        }
    }

    /// <summary>Minimum sample currently in the rolling window, or <c>0.0</c> when empty.</summary>
    public double Min
    {
        get
        {
            if (_count == 0)
            {
                return 0.0;
            }

            var min = double.PositiveInfinity;
            var start = OldestIndex();
            for (var i = 0; i < _count; i++)
            {
                var v = _ring[(start + i) % _ring.Length];
                if (v < min) min = v;
            }
            return min;
        }
    }

    /// <summary>Maximum sample currently in the rolling window, or <c>0.0</c> when empty.</summary>
    public double Max
    {
        get
        {
            if (_count == 0)
            {
                return 0.0;
            }

            var max = double.NegativeInfinity;
            var start = OldestIndex();
            for (var i = 0; i < _count; i++)
            {
                var v = _ring[(start + i) % _ring.Length];
                if (v > max) max = v;
            }
            return max;
        }
    }

    /// <summary>Arithmetic mean of samples currently in the rolling window, or <c>0.0</c> when empty.</summary>
    public double Average
    {
        get
        {
            if (_count == 0)
            {
                return 0.0;
            }

            var sum = 0.0;
            var start = OldestIndex();
            for (var i = 0; i < _count; i++)
            {
                sum += _ring[(start + i) % _ring.Length];
            }
            return sum / _count;
        }
    }

    public RollingMetricBuffer(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 1.");
        }

        _ring = new double[capacity];
    }

    /// <summary>
    /// Appends a finite sample to the buffer, evicting the oldest sample once <see cref="Capacity"/> is reached.
    /// Non-finite values (<see cref="double.NaN"/>, infinity) are ignored so telemetry glitches do not poison stats.
    /// </summary>
    public void Push(double value)
    {
        if (!double.IsFinite(value))
        {
            return;
        }

        _ring[_head] = value;
        _head = (_head + 1) % _ring.Length;
        if (_count < _ring.Length)
        {
            _count++;
        }
    }

    /// <summary>Resets the buffer to an empty state.</summary>
    public void Clear()
    {
        Array.Clear(_ring);
        _head = 0;
        _count = 0;
    }

    /// <summary>Returns all currently stored samples in chronological order (oldest first, newest last).</summary>
    public IReadOnlyList<double> Samples()
    {
        if (_count == 0)
        {
            return [];
        }

        var result = new double[_count];
        var start = OldestIndex();
        for (var i = 0; i < _count; i++)
        {
            result[i] = _ring[(start + i) % _ring.Length];
        }
        return result;
    }

    /// <summary>
    /// Normalizes all stored samples (oldest first) into the closed interval <c>[0.0, 1.0]</c>
    /// relative to <c>[<paramref name="minBound"/>, <paramref name="maxBound"/>]</c> for sparkline plotting.
    /// </summary>
    public IReadOnlyList<double> NormalizedSamples(double minBound, double maxBound)
    {
        if (_count == 0)
        {
            return [];
        }

        var result = new double[_count];
        var start = OldestIndex();
        var span = maxBound - minBound;

        if (!double.IsFinite(minBound) || !double.IsFinite(maxBound) || span <= 0.0)
        {
            for (var i = 0; i < _count; i++)
            {
                var v = _ring[(start + i) % _ring.Length];
                result[i] = v > maxBound ? 1.0 : 0.0;
            }
            return result;
        }

        for (var i = 0; i < _count; i++)
        {
            var v = _ring[(start + i) % _ring.Length];
            result[i] = Math.Clamp((v - minBound) / span, 0.0, 1.0);
        }

        return result;
    }

    private int OldestIndex() => _count == _ring.Length ? _head : 0;
}
