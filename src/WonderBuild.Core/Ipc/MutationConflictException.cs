using System;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// The editor refused to locate a change because the code it replaces no longer matches what it was generated from
/// (the editor's error message starts with "Conflict:"). The message is the editor's reason, shown to the user.
/// </summary>
public sealed class MutationConflictException : Exception
{
    public const string MessagePrefix = "Conflict:";

    public MutationConflictException(string message) : base(message)
    {
    }

    public static bool IsConflict(string? message) =>
        message != null && message.StartsWith(MessagePrefix, StringComparison.Ordinal);
}
