using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WonderBuild.Hands.Host.Rpc;

/// <summary>
/// A Hands pipe instance only this user can open. Windows' default pipe security lets every user and anonymous logons
/// read: another user could then connect, replace the Brain as the active connection (the newest one wins) and read its
/// notifications. So the pipe is created with its rules from the first instant: full access for this user and SYSTEM,
/// nobody else, and no clients from the network. PipeOptions.CurrentUserOnly would do it, but this host is netstandard2.0
/// (it runs in Visual Studio on .NET Framework), which lacks it. On Linux and macOS the pipe is a Unix socket that
/// .NET creates for its user. A client checks the other way round that the pipe it reached belongs to this user
/// (<see cref="IsOwnedByCurrentUser"/>).
/// </summary>
internal static class CurrentUserPipe
{
    public static NamedPipeServerStream Create(string pipeName)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        // D:P = a protected DACL (nothing inherited); GA = all access.
        string sddl = $"D:P(A;;GA;;;{CurrentUserSid()})(A;;GA;;;SY)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr descriptor, IntPtr.Zero))
        {
            throw new IOException($"Could not build the pipe's security ({new Win32Exception().Message}).");
        }
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = false,
            };
            var handle = CreateNamedPipeW(@"\\.\pipe\" + pipeName, PipeAccessDuplex | FileFlagOverlapped,
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients, PipeUnlimitedInstances, 0, 0, 0,
                ref attributes);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new IOException($"Could not create the pipe '{pipeName}' ({new Win32Exception(error).Message}).", error);
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    /// <summary>
    /// Windows: the connected pipe's owner is this process's user, or the owner its new objects get (an elevated process
    /// gives them to the Administrators group), as .NET's PipeOptions.CurrentUserOnly checks a server. False when another
    /// user created the pipe, or its owner cannot be read.
    /// </summary>
    internal static bool IsOwnedByCurrentUser(SafeHandle pipe)
    {
        uint error = GetSecurityInfo(pipe, SeKernelObject, OwnerSecurityInformation, out IntPtr ownerSid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out IntPtr descriptor);
        if (error != 0) return false;
        try
        {
            if (!ConvertSidToStringSidW(ownerSid, out IntPtr text)) return false;
            string owner;
            try
            {
                owner = Marshal.PtrToStringUni(text)!;
            }
            finally
            {
                LocalFree(text);
            }
            return owner == CurrentUserSid() || owner == TokenSid(TokenOwner);
        }
        catch (IOException)
        {
            return false;
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    /// <summary>The SID of the user this process runs as (S-1-5-21-…).</summary>
    internal static string CurrentUserSid() => TokenSid(TokenUser);

    /// <summary>A SID of this process's token: its user (TOKEN_USER) or the owner of the objects it creates (TOKEN_OWNER).</summary>
    private static string TokenSid(int informationClass)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out IntPtr token))
        {
            throw new IOException($"Could not read this process's user ({new Win32Exception().Message}).");
        }
        try
        {
            GetTokenInformation(token, informationClass, IntPtr.Zero, 0, out int length);
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!GetTokenInformation(token, informationClass, buffer, length, out _))
                {
                    throw new IOException($"Could not read this process's user ({new Win32Exception().Message}).");
                }
                // TOKEN_USER starts with SID_AND_ATTRIBUTES and TOKEN_OWNER with the SID: either way the SID pointer comes first.
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                if (!ConvertSidToStringSidW(sid, out IntPtr text))
                {
                    throw new IOException($"Could not read this process's user ({new Win32Exception().Message}).");
                }
                try
                {
                    return Marshal.PtrToStringUni(text)!;
                }
                finally
                {
                    LocalFree(text);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;
    private const uint PipeUnlimitedInstances = 255;
    private const uint TokenQuery = 0x0008;
    private const int TokenUser = 1;
    private const int TokenOwner = 4;
    private const int SeKernelObject = 6;
    private const uint OwnerSecurityInformation = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes securityAttributes);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision,
        out IntPtr securityDescriptor, IntPtr securityDescriptorSize);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information,
        int informationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeHandle handle, int objectType, uint securityInfo, out IntPtr owner,
        IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr securityDescriptor);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
