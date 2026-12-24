using System;
using System.IO;
using System.Text;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// A test's own pipe name: a prefix that says whose pipe it plays, and 8 hex characters of a new GUID. On Linux and
/// macOS .NET makes a pipe a Unix socket at <c>$TMPDIR/CoreFxPipe_&lt;name&gt;</c>, and macOS allows 104 bytes for
/// that path with its closing NUL. A macOS runner's <c>$TMPDIR</c> (<c>/var/folders/xx/&lt;30 characters&gt;/T/</c>)
/// takes 49, the prefix 11 more: a name has 43 characters at most there. The v1.0.3 tag's macOS run failed 57 tests on
/// names with a whole GUID (2026-12-19). Every test makes its pipe names here.
/// </summary>
internal static class TestPipeNames
{
    /// <summary>
    /// The longest name made here. It leaves room on a macOS runner for the suffix the app adds to some pipe names
    /// (<c>.control</c>, <c>.editor</c>: 8 characters) and for a <c>$TMPDIR</c> a little longer than a runner's.
    /// </summary>
    public const int MaxLength = 32;

    // macOS's sun_path (104 bytes) less its NUL; Linux allows 108.
    private const int MaxSocketPathBytes = 103;

    /// <summary>A new name: <paramref name="prefix"/>, a dash and 8 hex characters.</summary>
    public static string New(string prefix = "wbt")
    {
        string name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        if (name.Length > MaxLength)
        {
            throw new ArgumentException($"The test pipe name '{name}' is longer than {MaxLength} characters: shorten its prefix.", nameof(prefix));
        }
        if (!OperatingSystem.IsWindows())
        {
            // The socket path itself, for a temp folder longer than a runner's.
            string path = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name);
            if (Encoding.UTF8.GetByteCount(path) > MaxSocketPathBytes)
            {
                throw new InvalidOperationException($"The test pipe's socket path '{path}' is longer than {MaxSocketPathBytes} bytes: set a shorter TMPDIR.");
            }
        }
        return name;
    }
}
