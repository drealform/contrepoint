using System.ComponentModel;
using System.Diagnostics;

namespace WonderBuild.Core.Configuration.Secrets;

/// <summary>The result of a keyring command line tool.</summary>
public sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>Runs a keyring command line tool. A seam so the stores can be tested without a keyring.</summary>
public interface ICommandRunner
{
    /// <summary>
    /// Runs <paramref name="fileName"/> with <paramref name="arguments"/>, writing <paramref name="standardInput"/> to
    /// its stdin. Throws <see cref="SecretStoreException"/> when the tool cannot be started or does not finish.
    /// </summary>
    CommandResult Run(string fileName, IReadOnlyList<string> arguments, string? standardInput = null);
}

/// <summary>Runs the tool as a child process. INVARIANT: secrets go to stdin only, never into the arguments.</summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    // Long enough for the user to unlock the keyring when the desktop asks.
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    public CommandResult Run(string fileName, IReadOnlyList<string> arguments, string? standardInput = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new SecretStoreException($"{fileName} could not be started.");
        }
        catch (Win32Exception ex)
        {
            throw new SecretStoreException($"{fileName} is not installed or cannot be run.", ex);
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (standardInput != null) process.StandardInput.Write(standardInput);
            process.StandardInput.Close();

            if (!process.WaitForExit(_timeout))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new SecretStoreException($"{fileName} did not finish within {_timeout.TotalSeconds:0} s (is the keyring locked?).");
            }
            return new CommandResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
    }
}
