using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WonderBuild.Core.Audio.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsMicrophoneRecorder : IMicrophoneRecorder
{
    private const int ErrorNotFoundHResult = unchecked((int)0x80070490);
    private const int AudclntDeviceInvalidatedHResult = unchecked((int)0x88890004);
    private const int AccessDeniedHResult = unchecked((int)0x80070005);

    public Task<ReadOnlyMemory<float>> RecordAsync(Task finish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finish);
        return Task.Run(() => CaptureAsync(finish, cancellationToken), cancellationToken);
    }

    private static async Task<ReadOnlyMemory<float>> CaptureAsync(Task finish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var devices = new MMDeviceEnumerator();
        using var microphone = OpenDefaultMicrophone(devices);
        using var capture = CreateCapture(microphone);
        var buffer = new MicrophoneRecordingBuffer();
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnDataAvailable(object? sender, WaveInEventArgs e) =>
            buffer.Append(MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded)));
        void OnRecordingStopped(object? sender, StoppedEventArgs e) => stopped.TrySetResult(e.Exception);

        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StartCapture(capture);
            await WaitForStopAsync(capture, finish, buffer.Completed, stopped.Task, cancellationToken).ConfigureAwait(false);
            return buffer.Samples;
        }
        finally
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
        }
    }

    private static MMDevice OpenDefaultMicrophone(MMDeviceEnumerator devices)
    {
        try
        {
            return devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        }
        catch (COMException error)
        {
            throw CreateMicrophoneException(error);
        }
    }

    private static WasapiCapture CreateCapture(MMDevice microphone)
    {
        try
        {
            return new WasapiCapture(microphone)
            {
                WaveFormat = new WaveFormat(MicrophoneRecordingBuffer.SampleRate, 16, 1)
            };
        }
        catch (COMException error)
        {
            throw CreateMicrophoneException(error);
        }
    }

    private static void StartCapture(WasapiCapture capture)
    {
        try
        {
            capture.StartRecording();
        }
        catch (COMException error)
        {
            throw CreateMicrophoneException(error);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new InvalidOperationException(
                "Microphone access was denied. Allow microphone access in Windows Settings.", error);
        }
    }

    private static InvalidOperationException CreateMicrophoneException(COMException error) =>
        error.HResult switch
        {
            ErrorNotFoundHResult or AudclntDeviceInvalidatedHResult => new InvalidOperationException(
                "No microphone found. Connect or enable an audio input device.", error),
            AccessDeniedHResult => new InvalidOperationException(
                "Microphone access was denied. Allow microphone access in Windows Settings.", error),
            _ => new InvalidOperationException("Could not open the microphone.", error)
        };

    private static async Task WaitForStopAsync(
        WasapiCapture capture, Task finish, Task bufferComplete, Task<Exception?> stopped, CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAny(finish, bufferComplete, stopped)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            capture.StopRecording();
            await stopped.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (await stopped.ConfigureAwait(false) is { } error)
        {
            throw new InvalidOperationException("Microphone recording failed.", error);
        }
    }
}
