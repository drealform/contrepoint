namespace WonderBuild.Core.Audio;

public sealed class MicrophoneRecordingBuffer
{
    public const int SampleRate = 16_000;
    public const int SilenceTimeoutSeconds = 5;
    private const int MaximumSeconds = 120;
    private const double MinimumSpeechRms = 0.008; // Approximately -42 dBFS.

    private readonly int _speechFrameSamples;
    private readonly int _silenceTimeoutSamples;
    private readonly float[] _samples;
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _sampleCount;
    private int _frameSampleCount;
    private double _frameEnergy;
    private int _silentSampleCount;

    public MicrophoneRecordingBuffer() : this(SampleRate)
    {
    }

    public MicrophoneRecordingBuffer(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 50);
        _speechFrameSamples = sampleRate / 50;
        _silenceTimeoutSamples = checked(sampleRate * SilenceTimeoutSeconds);
        _samples = new float[checked(sampleRate * MaximumSeconds)];
    }

    public Task Completed => _completed.Task;
    public ReadOnlyMemory<float> Samples => _samples.AsMemory(0, _sampleCount);

    public void Append(ReadOnlySpan<short> input)
    {
        foreach (short sample in input)
        {
            if (!AppendSample(sample / 32768f))
            {
                return;
            }
        }
    }

    public bool AppendSample(float sample)
    {
        if (Completed.IsCompleted)
        {
            return false;
        }

        _samples[_sampleCount++] = sample;
        if (HasSilenceTimeout(sample))
        {
            _sampleCount -= _silentSampleCount;
        }
        else if (_sampleCount < _samples.Length)
        {
            return true;
        }

        _completed.TrySetResult();
        return false;
    }

    private bool HasSilenceTimeout(float sample)
    {
        _frameEnergy += sample * (double)sample;
        if (++_frameSampleCount < _speechFrameSamples)
        {
            return false;
        }

        bool hasSpeechLevel = _frameEnergy >= MinimumSpeechRms * MinimumSpeechRms * _speechFrameSamples;
        _silentSampleCount = hasSpeechLevel ? 0 : _silentSampleCount + _speechFrameSamples;
        _frameSampleCount = 0;
        _frameEnergy = 0;
        return _silentSampleCount >= _silenceTimeoutSamples;
    }
}
