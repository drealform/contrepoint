using System;
using System.IO;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// Turns the plugin's paths into the app's and back (docs/editor-protocol.md, WSL paths). The plugin never translates.
/// </summary>
public abstract class EditorPathMapper
{
    /// <summary>The plugin's paths are the app's own.</summary>
    public static EditorPathMapper Native { get; } = new NativeMapper();

    /// <summary>The plugin runs in a WSL distribution and the app on Windows.</summary>
    public static EditorPathMapper Wsl(string distro) => new WslMapper(distro);

    /// <summary>A path the plugin sent, as the app names it.</summary>
    public abstract string ToApp(string editorPath);

    /// <summary>A path of the app's, as the plugin names it.</summary>
    public abstract string ToEditor(string appPath);

    private sealed class NativeMapper : EditorPathMapper
    {
        public override string ToApp(string editorPath) => editorPath;

        public override string ToEditor(string appPath) => appPath;
    }

    private sealed class WslMapper : EditorPathMapper
    {
        private static readonly Regex MountedDrive = new(@"^/mnt/([a-zA-Z])(?:/(.*))?$", RegexOptions.CultureInvariant);
        private static readonly Regex WindowsDrive = new(@"^([a-zA-Z]):(?:[\\/](.*))?$", RegexOptions.CultureInvariant);
        private readonly string _distro;
        private readonly string[] _shareRoots;

        public WslMapper(string distro)
        {
            // WSL's own rule for names: letters, digits, '.', '_' and '-'. The name becomes a share path's first folder.
            if (!BrainControlServerNames.IsBare(distro) || distro.Trim('.').Length == 0)
            {
                throw new ArgumentException("The WSL distribution name is not valid.", nameof(distro));
            }
            _distro = distro;
            _shareRoots = new[] { $@"\\wsl.localhost\{distro}", $@"\\wsl$\{distro}" };
        }

        public override string ToApp(string editorPath)
        {
            // Neovim in WSL names only Linux paths. Anything else (C:\..., \\host\share\..., a relative path) would reach
            // the app's file access as it is, a UNC path even as a connection to another machine: refused.
            if (string.IsNullOrEmpty(editorPath) || editorPath[0] != '/')
            {
                throw new InvalidDataException($"The WSL editor sent a path that is not a Linux path: '{editorPath}'.");
            }
            var drive = MountedDrive.Match(editorPath);
            if (drive.Success)
            {
                string rest = drive.Groups[2].Value.Replace('/', '\\');
                return $@"{char.ToUpperInvariant(drive.Groups[1].Value[0])}:\{rest}";
            }
            return _shareRoots[0] + editorPath.Replace('/', '\\');
        }

        public override string ToEditor(string appPath)
        {
            if (string.IsNullOrEmpty(appPath)) return appPath;
            foreach (string root in _shareRoots)
            {
                if (appPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    && (appPath.Length == root.Length || appPath[root.Length] is '\\' or '/'))
                {
                    string rest = appPath.Substring(root.Length).Replace('\\', '/');
                    return rest.Length == 0 ? "/" : rest;
                }
            }
            var drive = WindowsDrive.Match(appPath);
            if (drive.Success)
            {
                string rest = drive.Groups[2].Value.Replace('\\', '/').TrimEnd('/');
                string mount = $"/mnt/{char.ToLowerInvariant(drive.Groups[1].Value[0])}";
                return rest.Length == 0 ? mount : $"{mount}/{rest}";
            }
            return appPath;
        }

        public override string ToString() => $"WSL ({_distro})";
    }
}
