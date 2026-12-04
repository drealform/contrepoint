namespace WonderBuild.Core.Audio;

public interface IMicrophoneRecorder
{
    Task<ReadOnlyMemory<float>> RecordAsync(Task finish, CancellationToken cancellationToken);
}
