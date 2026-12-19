using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// Windows: how a plugin knows the editor pipe it reached is the app's (docs/editor-protocol.md, Transport). Another
/// local user could create the pipe's name before the app does; a plugin that connected to it would serve that user's
/// program the workspace. Once the app has claimed its editor pipe it writes a fresh random token to a file only the
/// user, SYSTEM and Administrators can read, and sends it in <c>editor/hello</c> as <see cref="HelloParam"/>. A plugin
/// reads the file for the pipe it dialed and answers only a hello that carries its token. No file, or one it cannot
/// read, and the plugin does not answer at all (an app older than the plugin, or none started for this profile).
/// </summary>
public static class EditorPipeToken
{
    /// <summary>The hello's parameter that carries the token.</summary>
    public const string HelloParam = "pipeToken";

    /// <summary>
    /// What a plugin tells its user, once, when it does not answer the pipe for want of a token file it can read, or of
    /// a hello that carries a token at all: the app is older than the plugin, or was not started for this profile.
    /// </summary>
    public const string UpdateOrRestartMessage =
        "The Contrepoint app on the editor pipe is older than this plugin, or was not started for this profile: update or restart the Contrepoint app.";

    /// <summary>
    /// The folder of a profile's token files: <c>%LOCALAPPDATA%\Contrepoint\pipe</c> for the default profile, else
    /// <c>&lt;root&gt;\Contrepoint\pipe</c> (as WslEditorDiscovery.FolderFor places the WSL folder). A relative path when
    /// the user's local app data folder is not known: a plugin refuses it (<see cref="EditorPluginClient"/>).
    /// </summary>
    public static string FolderFor(string? profileRoot) =>
        profileRoot == null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Contrepoint", "pipe")
            : Path.Combine(profileRoot, "Contrepoint", "pipe");

    /// <summary>The token file of the editor pipe <paramref name="editorPipeName"/> (<see cref="EditorProtocol.PipeName"/>).</summary>
    public static string FileFor(string? profileRoot, string editorPipeName) =>
        Path.Combine(FolderFor(profileRoot), editorPipeName + ".token");

    /// <summary>
    /// Writes a fresh token (32 random bytes, hex) to <paramref name="file"/> and returns it. On Windows the folder and the
    /// file get a protected access list (this user, SYSTEM, Administrators; nothing inherited), as a profile root given
    /// on the command line may lie in a folder other users can read. The token goes to a new randomly named <c>.tmp</c>
    /// file, renamed over the old one (retried briefly while a plugin is reading it); the <c>.tmp</c> file is removed
    /// when that fails.
    /// </summary>
    public static string Write(string file)
    {
        string token = Hex(RandomBytes(32));
        byte[] content = new UTF8Encoding(false).GetBytes(token);
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(folder);
        bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        if (windows) OwnerOnly.Protect(folder);

        string tmp = file + "." + Hex(RandomBytes(8)) + ".tmp";
        try
        {
            if (windows)
            {
                OwnerOnly.WriteNew(tmp, content);
                OwnerOnly.MoveOver(tmp, file);
            }
            else
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)) stream.Write(content, 0, content.Length);
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
        }
        catch
        {
            try
            {
                File.Delete(tmp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left behind: a random name nobody reads.
            }
            throw;
        }
        return token;
    }

    /// <summary>
    /// The token in <paramref name="file"/>, or null when there is no file (no app of this version has served the pipe
    /// for this profile: an older app, or none started). Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when the file is there but cannot be read. Opened sharing delete, so a
    /// read never holds up the app's rename over the file.
    /// </summary>
    public static string? Read(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            return reader.ReadToEnd().Trim();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="given"/> is <paramref name="expected"/>, compared in constant time; an empty expected token matches nothing.</summary>
    public static bool Matches(string expected, string? given)
    {
        if (expected.Length == 0 || given == null) return false;
        byte[] a = Encoding.UTF8.GetBytes(expected);
        byte[] b = Encoding.UTF8.GetBytes(given);
        int diff = a.Length ^ b.Length;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ (i < b.Length ? b[i] : 0);
        return diff == 0;
    }

    private static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        return bytes;
    }

    private static string Hex(byte[] bytes)
    {
        var hex = new StringBuilder(bytes.Length * 2);
        foreach (byte b in bytes) hex.Append(b.ToString("x2"));
        return hex.ToString();
    }

    /// <summary>Windows: files and folders only this user, SYSTEM and Administrators can open (netstandard2.0 has no ACL API).</summary>
    private static class OwnerOnly
    {
        private const uint GenericWrite = 0x40000000;
        private const uint CreateNew = 1;
        private const uint FileAttributeNormal = 0x80;
        private const uint MoveFileReplaceExisting = 0x1;
        private const uint MoveFileWriteThrough = 0x8;
        private const int SeFileObject = 1;
        private const uint DaclSecurityInformation = 0x4;
        private const uint ProtectedDaclSecurityInformation = 0x80000000;
        private const int ErrorAccessDenied = 5;
        private const int ErrorSharingViolation = 32;

        /// <summary>D:P = a protected access list (nothing inherited); FA = all file access; OICI = passed on to what is inside.</summary>
        private static string Sddl(bool folder)
        {
            string inherit = folder ? "OICI" : "";
            return $"D:P(A;{inherit};FA;;;{CurrentUserPipe.CurrentUserSid()})(A;{inherit};FA;;;SY)(A;{inherit};FA;;;BA)";
        }

        /// <summary>Gives <paramref name="folder"/> the protected list. Fails (IOException) when this user may not, e.g. a folder another user owns.</summary>
        public static void Protect(string folder)
        {
            WithDescriptor(Sddl(folder: true), descriptor =>
            {
                if (!GetSecurityDescriptorDacl(descriptor, out bool present, out IntPtr dacl, out _) || !present)
                {
                    throw new IOException($"Could not build the access list of '{folder}' ({new Win32Exception().Message}).");
                }
                uint error = SetNamedSecurityInfoW(folder, SeFileObject, DaclSecurityInformation | ProtectedDaclSecurityInformation,
                    IntPtr.Zero, IntPtr.Zero, dacl, IntPtr.Zero);
                if (error != 0) throw new IOException($"Could not restrict '{folder}' to this user ({new Win32Exception((int)error).Message}).", (int)error);
            });
        }

        /// <summary>Creates <paramref name="file"/> (it must not exist) with the protected list from its first instant, and writes <paramref name="content"/>.</summary>
        public static void WriteNew(string file, byte[] content)
        {
            WithDescriptor(Sddl(folder: false), descriptor =>
            {
                var attributes = new SecurityAttributes
                {
                    Length = Marshal.SizeOf<SecurityAttributes>(),
                    SecurityDescriptor = descriptor,
                    InheritHandle = false,
                };
                using var handle = CreateFileW(file, GenericWrite, 0, ref attributes, CreateNew, FileAttributeNormal, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new IOException($"Could not create '{file}' ({new Win32Exception(error).Message}).", error);
                }
                using var stream = new FileStream(handle, FileAccess.Write);
                stream.Write(content, 0, content.Length);
                stream.Flush(flushToDisk: true);
            });
        }

        /// <summary>
        /// Renames <paramref name="from"/> over <paramref name="to"/>, keeping <paramref name="from"/>'s access list
        /// (File.Replace would keep the old file's). A reader that does not share delete holds it up: tried for about a second.
        /// </summary>
        public static void MoveOver(string from, string to)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (MoveFileExW(from, to, MoveFileReplaceExisting | MoveFileWriteThrough)) return;
                int error = Marshal.GetLastWin32Error();
                if ((error != ErrorAccessDenied && error != ErrorSharingViolation) || attempt >= 20)
                {
                    throw new IOException($"Could not write '{to}' ({new Win32Exception(error).Message}).", error);
                }
                Thread.Sleep(50);
            }
        }

        private static void WithDescriptor(string sddl, Action<IntPtr> use)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr descriptor, IntPtr.Zero))
            {
                throw new IOException($"Could not build an access list ({new Win32Exception().Message}).");
            }
            try
            {
                use(descriptor);
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr SecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SecurityAttributes securityAttributes,
            uint creationDisposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileExW(string existing, string replacement, uint flags);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision,
            out IntPtr securityDescriptor, IntPtr securityDescriptorSize);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSecurityDescriptorDacl(IntPtr descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present,
            out IntPtr dacl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint SetNamedSecurityInfoW(string name, int objectType, uint securityInfo, IntPtr owner, IntPtr group,
            IntPtr dacl, IntPtr sacl);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}

/// <summary>
/// A plugin closed a connection on the editor pipe, or did not answer it: it could not read the app's token file, or
/// what came first was not the app's hello with its token.
/// </summary>
public sealed class EditorPipeTokenException : IOException
{
    public EditorPipeTokenException(string message, bool appTooOld = false) : base(message)
    {
        AppTooOld = appTooOld;
    }

    /// <summary>
    /// True when the user should hear <see cref="EditorPipeToken.UpdateOrRestartMessage"/>: no token file, one that
    /// cannot be read, or a hello without any token (an app older than the plugin). False for a hello with another token.
    /// </summary>
    public bool AppTooOld { get; }
}
