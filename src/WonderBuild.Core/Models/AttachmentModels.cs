using System;

namespace WonderBuild.Core.Models;

public enum AttachmentKind
{
    Image,
    TextFile,
    BinaryDocument
}

[Flags]
public enum AttachmentPhases
{
    None        = 0,
    Discovery   = 1 << 0,
    Planning    = 1 << 1,
    CodeGen     = 1 << 2,

    Default     = Planning,
    All         = Discovery | Planning | CodeGen
}

public sealed record PromptAttachment(
    string FileName,
    string MimeType,
    AttachmentKind Kind,
    ReadOnlyMemory<byte> Data,
    int? ExplicitTokenCount = null)
{
    public long ByteLength => Data.Length;

    public static PromptAttachment FromBytes(
        string fileName,
        string mimeType,
        ReadOnlyMemory<byte> data,
        AttachmentKind? kind = null,
        int? explicitTokenCount = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);

        var resolvedKind = kind ?? ResolveKindFromMime(mimeType);
        return new PromptAttachment(fileName, mimeType, resolvedKind, data, explicitTokenCount);
    }

    private static AttachmentKind ResolveKindFromMime(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        var m when m.StartsWith("image/") => AttachmentKind.Image,
        "text/plain" or "text/markdown" or "text/csv" or "application/json" or "application/xml" => AttachmentKind.TextFile,
        _ => AttachmentKind.BinaryDocument
    };
}