using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WonderBuild.Core.Audio.Windows;

/// <summary>
/// The parts of a reading as one unbroken sound. A Bluetooth headset swallows the first moments of every new sound, so only
/// the first part opens the device: between parts there is silence, and the next one goes on in the same sound.
/// INVARIANT: without a next part the sound ends after <see cref="Linger"/>: an open one keeps the PC awake.
/// </summary>
internal sealed class NarrationStream : ISampleProvider
{
    private const int SampleRate = 48_000, Channels = 2;

    /// <summary>Silence that wakes the device, before the first words and after a pause.</summary>
    public static readonly TimeSpan WakeUp = TimeSpan.FromMilliseconds(250);

    /// <summary>Silence after a part before it counts as ended: its last words have then left the output buffer.</summary>
    public static readonly TimeSpan Tail = TimeSpan.FromMilliseconds(100);

    /// <summary>How long it waits for the next part.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private ISampleProvider? _part;
    private TaskCompletionSource? _ended;
    private int _lead = Samples(WakeUp);
    private int _tail;
    private int _idle;
    private bool _closed;
    private volatile float _volume = 1f;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    public float Volume
    {
        get => _volume;
        set => _volume = value;
    }

    private static int Samples(TimeSpan time) => (int)(time.TotalSeconds * SampleRate) * Channels;

    /// <summary>
    /// Plays <paramref name="part"/> next, in place of one still playing. The task ends when it has been heard, and is
    /// cancelled when it is replaced or the sound is closed. Null when the sound has already ended.
    /// </summary>
    public Task? TryPlay(ISampleProvider part)
    {
        lock (_lock)
        {
            if (_closed) return null;
            _ended?.TrySetCanceled();
            _ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _part = InThisFormat(part);
            _tail = Samples(Tail);
            _idle = 0;
            return _ended.Task;
        }
    }

    private static ISampleProvider InThisFormat(ISampleProvider part)
    {
        if (part.WaveFormat.SampleRate != SampleRate) part = new WdlResamplingSampleProvider(part, SampleRate);
        return part.WaveFormat.Channels == 1 ? new MonoToStereoSampleProvider(part) : part;
    }

    /// <summary>The device slept (a pause): it is woken again before the words go on.</summary>
    public void WakeDevice()
    {
        lock (_lock) _lead = Samples(WakeUp);
    }

    /// <summary>Ends the sound. The part still playing is cancelled, or fails with <paramref name="error"/>.</summary>
    public void Close(Exception? error = null)
    {
        lock (_lock)
        {
            _closed = true;
            _part = null; // INVARIANT: after this no part is read any more, so its file can be closed
            if (error != null) _ended?.TrySetException(error);
            else _ended?.TrySetCanceled();
            _ended = null;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            int done = 0;
            while (done < count && !_closed)
            {
                int left = count - done;
                if (_lead > 0)
                {
                    done += Silence(ref _lead, buffer, offset + done, left);
                }
                else if (_part != null)
                {
                    int read = ReadPart(buffer, offset + done, left);
                    if (read == 0) _part = null;
                    done += read;
                }
                else if (_ended != null)
                {
                    done += Silence(ref _tail, buffer, offset + done, left);
                    if (_tail > 0) continue;
                    _ended.TrySetResult();
                    _ended = null;
                }
                else if (_idle < Samples(Linger))
                {
                    Array.Clear(buffer, offset + done, left);
                    _idle += left;
                    done += left;
                }
                else
                {
                    _closed = true;
                }
            }
            return done;
        }
    }

    private int ReadPart(float[] buffer, int offset, int count)
    {
        int read;
        try
        {
            read = _part!.Read(buffer, offset, count);
        }
        catch (Exception ex)
        {
            _ended?.TrySetException(ex);
            _ended = null;
            return 0;
        }
        float volume = _volume;
        for (int i = offset; i < offset + read; i++) buffer[i] *= volume;
        return read;
    }

    private static int Silence(ref int left, float[] buffer, int offset, int count)
    {
        int samples = Math.Min(left, count);
        Array.Clear(buffer, offset, samples);
        left -= samples;
        return samples;
    }
}
