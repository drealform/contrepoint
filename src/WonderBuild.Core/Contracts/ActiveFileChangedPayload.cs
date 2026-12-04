namespace WonderBuild.Core.Ipc.Contracts;

public record ActiveFileChangedPayload(string FilePath, int Version);
