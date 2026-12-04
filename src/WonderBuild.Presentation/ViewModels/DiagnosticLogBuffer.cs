using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderBuild.Presentation.ViewModels.Components;

internal sealed class DiagnosticLogBuffer(int tailLimit) : IDisposable
{
    private readonly StringBuilder _tail = new();
    private FileStream? _spool;

    public long Length { get; private set; }

    public void Append(ReadOnlySpan<char> text, bool endLine = false)
    {
        ReadOnlySpan<char> lineEnding = endLine ? Environment.NewLine.AsSpan() : default;
        long length = Length + text.Length + lineEnding.Length;
        if (length > tailLimit)
        {
            var spool = _spool ??= OpenSpool();
            spool.Position = Length * sizeof(char);
            spool.Write(MemoryMarshal.AsBytes(text));
            spool.Write(MemoryMarshal.AsBytes(lineEnding));
        }

        AppendTail(text);
        AppendTail(lineEnding);
        Length = length;
    }

    public string Read(long start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (start > Length - length) throw new ArgumentOutOfRangeException(nameof(length));

        long tailStart = Length - _tail.Length;
        if (start >= tailStart) return _tail.ToString((int)(start - tailStart), length);

        var spool = _spool ?? throw new InvalidOperationException("The diagnostics spool is missing.");
        spool.Position = start * sizeof(char);
        return string.Create(length, spool, static (text, file) => file.ReadExactly(MemoryMarshal.AsBytes(text)));
    }

    public void Clear()
    {
        _spool?.Dispose();
        _spool = null;
        _tail.Clear();
        Length = 0;
    }

    public void Dispose() => Clear();

    private void AppendTail(ReadOnlySpan<char> text)
    {
        int count = Math.Min(text.Length, tailLimit);
        int discard = _tail.Length - (tailLimit - count);
        if (discard > 0) _tail.Remove(0, discard);
        _tail.Append(text[^count..]);
    }

    private FileStream OpenSpool()
    {
        string path = Path.Combine(Path.GetTempPath(), $"Contrepoint-diagnostics-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.DeleteOnClose
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var file = new FileStream(path, options);
        try
        {
            foreach (var chunk in _tail.GetChunks()) file.Write(MemoryMarshal.AsBytes(chunk.Span));
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
