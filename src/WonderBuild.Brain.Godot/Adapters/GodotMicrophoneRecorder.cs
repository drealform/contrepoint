using System.Diagnostics;
using Godot;
using NAudio.Dsp;
using WonderBuild.Core.Audio;

namespace WonderBuild.Brain.Godot.Adapters;

public sealed partial class GodotMicrophoneRecorder : Node, IMicrophoneRecorder
{
    private const double PollIntervalSeconds = 0.25;

    // A real microphone always carries some noise; nothing but exact zeros this long means no input at all.
    private const double NoSignalTimeoutSeconds = 2.0;
    private static readonly StringName CaptureBus = new("WonderBuild Dictation");

    private AudioStreamPlayer _player = null!;
    private global::Godot.Timer _poll = null!;
    private AudioEffectCapture _effect = null!;
    private int _busIndex = -1;
    private Capture? _active;

    public override void _Ready()
    {
        if (AudioServer.GetBusIndex(CaptureBus) >= 0)
        {
            throw new InvalidOperationException("The dictation audio bus already exists.");
        }

        _busIndex = AudioServer.BusCount;
        AudioServer.AddBus();
        AudioServer.SetBusName(_busIndex, CaptureBus);
        // Audio effects receive the signal before mute is applied to the bus output.
        AudioServer.SetBusMute(_busIndex, true);
        _effect = new AudioEffectCapture { BufferLength = 2 };
        AudioServer.AddBusEffect(_busIndex, _effect);
        AudioServer.SetBusEffectEnabled(_busIndex, 0, false);

        _player = new AudioStreamPlayer { Bus = CaptureBus, ProcessMode = ProcessModeEnum.Always };
        AddChild(_player);
        _poll = new global::Godot.Timer
        {
            WaitTime = PollIntervalSeconds,
            IgnoreTimeScale = true,
            ProcessMode = ProcessModeEnum.Always
        };
        AddChild(_poll);
        _poll.Timeout += OnPoll;
    }

    public async Task<ReadOnlyMemory<float>> RecordAsync(Task finish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finish);
        cancellationToken.ThrowIfCancellationRequested();
        if (OS.GetThreadCallerId() != OS.GetMainThreadId() || !IsNodeReady() || _busIndex < 0)
        {
            throw new InvalidOperationException("Microphone recording requires a ready Godot node on the main thread.");
        }

        if (_active != null)
        {
            throw new InvalidOperationException("A microphone recording is already in progress.");
        }

        var capture = new Capture(finish, cancellationToken, checked((int)AudioServer.GetMixRate()));
        _active = capture;
        BeginCapture(capture, cancellationToken);
        var samples = await capture.Result.Task.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => Resample(samples, capture.MixRate, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private void BeginCapture(Capture capture, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _effect.ClearBuffer();
            capture.DiscardedFramesAtStart = _effect.GetDiscardedFrames();
            // INVARIANT: error printing is off only while recording and restored in FinishCapture. An input driver that
            // cannot read the microphone (Godot's WASAPI with a 4-channel array) logs an error per audio buffer, and
            // that flood froze the main loop; the no-signal check below then ends the recording with a message.
            capture.PrintedErrorMessages = Engine.PrintErrorMessages;
            Engine.PrintErrorMessages = false;
            AudioServer.SetBusEffectEnabled(_busIndex, 0, true);
            _player.Stream = new AudioStreamMicrophone();
            _player.Play();
            capture.TokenRegistration = cancellationToken.Register(() => WakePoll(capture));
            _ = capture.Finish.ContinueWith(
                _ => WakePoll(capture),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            _poll.Start();
        }
        catch (Exception error)
        {
            FinishCapture(capture, error);
        }
    }

    private void WakePoll(Capture capture)
    {
        Callable.From(() =>
        {
            if (IsInstanceValid(this) && ReferenceEquals(_active, capture))
            {
                OnPoll();
            }
        }).CallDeferred();
    }

    private void OnPoll()
    {
        if (_active is not { } capture)
        {
            return;
        }

        try
        {
            capture.Token.ThrowIfCancellationRequested();
            ReadAvailableFrames(capture);
            if (!capture.HeardSignal && Stopwatch.GetElapsedTime(capture.StartedAt).TotalSeconds >= NoSignalTimeoutSeconds)
            {
                throw new InvalidOperationException(
                    $"The microphone '{AudioServer.InputDevice}' sends no signal: it is muted, or Godot cannot read its format " +
                    "(for example a microphone with more than 2 channels). Try another microphone.");
            }

            if (capture.Finish.IsCompleted || capture.Buffer.Completed.IsCompleted ||
                Stopwatch.GetElapsedTime(capture.LastFramesAt).TotalSeconds >= MicrophoneRecordingBuffer.SilenceTimeoutSeconds)
            {
                FinishCapture(capture);
            }
        }
        catch (OperationCanceledException) when (capture.Token.IsCancellationRequested)
        {
            FinishCapture(capture, canceled: true);
        }
        catch (Exception error)
        {
            FinishCapture(capture, error);
        }
    }

    private void ReadAvailableFrames(Capture capture)
    {
        if (_effect.GetDiscardedFrames() != capture.DiscardedFramesAtStart)
        {
            throw new InvalidOperationException("The microphone buffer overflowed. Try dictating again.");
        }

        int count = _effect.GetFramesAvailable();
        if (count == 0)
        {
            return;
        }

        capture.LastFramesAt = Stopwatch.GetTimestamp();
        // The Godot binding marshals one batch per timer tick. Sample processing reuses the recording buffer.
        foreach (Vector2 frame in _effect.GetBuffer(count))
        {
            if (frame.X != 0f || frame.Y != 0f) capture.HeardSignal = true;
            if (!capture.Buffer.AppendSample((frame.X + frame.Y) * 0.5f))
            {
                return;
            }
        }
    }

    private void FinishCapture(Capture capture, Exception? error = null, bool canceled = false)
    {
        _active = null;
        Engine.PrintErrorMessages = capture.PrintedErrorMessages;
        capture.TokenRegistration.Dispose();
        _poll.Stop();
        _player.Stop();
        _player.Stream = null;
        AudioServer.SetBusEffectEnabled(_busIndex, 0, false);
        _effect.ClearBuffer();

        if (canceled || capture.Token.IsCancellationRequested)
        {
            capture.Result.TrySetCanceled(capture.Token);
        }
        else if (error != null)
        {
            capture.Result.TrySetException(error);
        }
        else
        {
            capture.Result.TrySetResult(capture.Buffer.Samples);
        }
    }

    public override void _ExitTree()
    {
        if (_active is { } capture)
        {
            FinishCapture(capture, canceled: true);
        }

        if (IsInstanceValid(_poll))
        {
            _poll.Timeout -= OnPoll;
        }

        if (_busIndex >= 0)
        {
            AudioServer.RemoveBus(_busIndex);
            _busIndex = -1;
            _effect.Dispose();
        }
    }

    private static ReadOnlyMemory<float> Resample(ReadOnlyMemory<float> samples, int mixRate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int outputRate = MicrophoneRecordingBuffer.SampleRate;
        if (samples.IsEmpty || mixRate == outputRate)
        {
            return samples;
        }

        var resampler = new WdlResampler();
        resampler.SetMode(true, 2, false);
        resampler.SetFilterParms();
        resampler.SetFeedMode(true);
        resampler.SetRates(mixRate, outputRate);
        int inputFrames = resampler.ResamplePrepare(samples.Length, 1, out float[] input, out int offset);
        samples.Span.CopyTo(input.AsSpan(offset, inputFrames));
        var output = new float[checked((int)Math.Ceiling((double)samples.Length * outputRate / mixRate))];
        int written = resampler.ResampleOut(output, 0, inputFrames, output.Length, 1);
        cancellationToken.ThrowIfCancellationRequested();
        return output.AsMemory(0, written);
    }

    private sealed class Capture(Task finish, CancellationToken token, int mixRate)
    {
        public Task Finish { get; } = finish;
        public CancellationToken Token { get; } = token;
        public int MixRate { get; } = mixRate;
        public MicrophoneRecordingBuffer Buffer { get; } = new(mixRate);
        public TaskCompletionSource<ReadOnlyMemory<float>> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long LastFramesAt { get; set; } = Stopwatch.GetTimestamp();
        public long StartedAt { get; } = Stopwatch.GetTimestamp();
        public bool HeardSignal { get; set; }
        public bool PrintedErrorMessages { get; set; } = Engine.PrintErrorMessages;
        public long DiscardedFramesAtStart { get; set; }
        public CancellationTokenRegistration TokenRegistration { get; set; }
    }
}
