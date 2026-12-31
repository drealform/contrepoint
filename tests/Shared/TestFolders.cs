using System;
using System.IO;
using System.Threading;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// Removes a test's temporary folder. A virus scanner or a process that is ending can hold a file in it a moment longer:
/// the delete is tried again, and a folder still held after that stays in the temp folder. The test has passed by then,
/// and its cleanup must not fail it.
/// </summary>
internal static class TestFolders
{
    private const int Attempts = 10;

    public static void Delete(string path)
    {
        for (int attempt = 1; attempt <= Attempts && Directory.Exists(path); attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }
}
