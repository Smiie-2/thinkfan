using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace ThinkFan.Ipc;

[SupportedOSPlatform("windows")]
public static class LocalServicePipe
{
    public const string Name = "thinkfan-e14-service-v1";
    private const PipeAccessRights ClientRights = (PipeAccessRights)0x0012019B; // read/write, NOT create-instance

    public static NamedPipeServerStream Create(SecurityIdentifier user) => CreateNative(Name,
        $"O:SYD:P(D;;GA;;;NU)(D;;GA;;;AN)(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x0012019b;;;{user.Value})");

    public static NamedPipeClientStream CreateClient() => new(".", Name, ClientRights,
        PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);

    /// <summary>
    /// Opens a client on an explicitly named pipe. Only the packaged-app verification harness uses
    /// this: it lets the real UI binary talk to a private, simulated fixture instead of the
    /// production service. The owner is still checked by the caller.
    /// </summary>
    public static NamedPipeClientStream CreateClientFor(string pipeName) => new(".", pipeName, ClientRights,
        PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);

    /// <summary>Owner SID of a connected pipe, or null when it cannot be read.</summary>
    public static SecurityIdentifier? OwnerOf(NamedPipeClientStream pipe) => GetOwner(pipe);

    public static bool IsSystemOwned(NamedPipeClientStream pipe) =>
        GetOwner(pipe)?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true;

    internal static SecurityIdentifier? GetOwner(NamedPipeClientStream pipe)
    {
        // GetSecurityInfo works on pipe handles; do not impersonate or trust identity fields in JSON.
        var dd = GetSecurityInfo(pipe.SafePipeHandle, 6 /* SE_KERNEL_OBJECT */, 1 /* OWNER_SECURITY_INFORMATION */,
            out var owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var descriptor);
        try { return dd == 0 && owner != IntPtr.Zero ? new SecurityIdentifier(owner) : null; }
        finally { if (descriptor != IntPtr.Zero) _ = LocalFree(descriptor); }
    }

    // Native API is needed for PIPE_REJECT_REMOTE_CLIENTS and FILE_FLAG_FIRST_PIPE_INSTANCE.
    internal static NamedPipeServerStream CreateNative(string name, string sddl)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attributes = new SecurityAttributes { Size = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            var handle = CreateNamedPipe(@"\\.\pipe\" + name, 0x40080003, 0x8, 1, 4096, 4096, 0, ref attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { _ = LocalFree(descriptor); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Size; public IntPtr Descriptor; public int Inherit; }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, IntPtr size);

    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode,
        uint maxInstances, uint outputSize, uint inputSize, uint timeout, ref SecurityAttributes attributes);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(SafePipeHandle handle, int objectType, uint securityInfo,
        out IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
