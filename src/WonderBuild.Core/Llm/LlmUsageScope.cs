using System;
using System.Threading;

namespace WonderBuild.Core.Llm;

/// <summary>
/// Adds up the tokens of every model call made inside it: every phase, batch, retry and fallback of one task run. The
/// transport records each call once, when it ends; the scope flows with the async calls made after
/// <see cref="Begin"/>, so runs side by side each keep their own.
/// </summary>
public sealed class LlmUsageScope : IDisposable
{
    private static readonly AsyncLocal<LlmUsageScope?> _current = new();

    private readonly LlmUsageScope? _outer;
    private readonly object _gate = new();
    private long _input, _output, _cached;
    private int _calls;
    private bool _disposed;

    private LlmUsageScope(LlmUsageScope? outer) => _outer = outer;

    /// <summary>Starts a scope for the code that runs after it in this async flow; dispose it to end it.</summary>
    public static LlmUsageScope Begin()
    {
        var scope = new LlmUsageScope(_current.Value);
        _current.Value = scope;
        return scope;
    }

    /// <summary>Records one finished model call (succeeded, failed or cancelled) in the current scope, if any.</summary>
    public static void Record(int inputTokens, int outputTokens, int cachedTokens) => _current.Value?.Add(inputTokens, outputTokens, cachedTokens);

    /// <summary>The number of calls recorded.</summary>
    public int Calls
    {
        get { lock (_gate) return _calls; }
    }

    /// <summary>What all the recorded calls used; null when no call was made.</summary>
    public TokenUsageInfo? Total
    {
        get
        {
            lock (_gate)
            {
                if (_calls == 0) return null;
                return new TokenUsageInfo(Clamp(_input), Clamp(_output), Clamp(_input + _output), Clamp(_cached), IsFinal: true);
            }
        }
    }

    private void Add(int input, int output, int cached)
    {
        lock (_gate)
        {
            _input += Math.Max(0, input);
            _output += Math.Max(0, output);
            _cached += Math.Max(0, cached);
            _calls++;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(_current.Value, this)) _current.Value = _outer;
    }

    private static int Clamp(long value) => (int)Math.Min(int.MaxValue, value);
}
