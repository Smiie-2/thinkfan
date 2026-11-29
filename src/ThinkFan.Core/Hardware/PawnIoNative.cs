using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ThinkFan.Core.Hardware;

/// <summary>
/// P/Invoke surface of PawnIOLib.dll (namazso's PawnIO user-mode library).
/// </summary>
/// <remarks>
/// Signatures copied verbatim from <c>C:\Program Files\PawnIO\PawnIOLib.h</c> (installed 2025-10-13):
/// <code>
/// PAWNIOAPI pawnio_version(PULONG version);
/// PAWNIOAPI pawnio_open(PHANDLE handle);
/// PAWNIOAPI pawnio_load(HANDLE handle, const UCHAR* blob, SIZE_T size);
/// PAWNIOAPI pawnio_execute(HANDLE handle, PCSTR name, const ULONG64* in, SIZE_T in_size,
///                          PULONG64 out, SIZE_T out_size, PSIZE_T return_size);
/// PAWNIOAPI pawnio_close(HANDLE handle);
/// </code>
/// where <c>PAWNIOAPI</c> expands to <c>EXTERN_C __declspec(dllimport) HRESULT STDAPICALLTYPE</c>
/// and <c>STDAPICALLTYPE</c> is <c>__stdcall</c>.
///
/// This type is only ever instantiated on a machine that has PawnIO installed and only by code
/// that has decided to touch real hardware. The build host is not that machine: nothing in this
/// project calls these methods during tests (see <see cref="PawnIoPortIo"/> remarks).
/// </remarks>
internal static class PawnIoNative
{
    private const string LibraryName = "PawnIOLib.dll";

    /// <summary>HRESULT returned by a successful PawnIO call.</summary>
    internal const int S_OK = 0;

    [DllImport(LibraryName, ExactSpelling = true)]
    private static extern int pawnio_version(out uint version);

    [DllImport(LibraryName, ExactSpelling = true)]
    private static extern int pawnio_open(out nint handle);

    [DllImport(LibraryName, ExactSpelling = true)]
    private static extern int pawnio_load(nint handle, byte[] blob, nuint size);

    [DllImport(LibraryName, ExactSpelling = true)]
    private static extern int pawnio_execute(
        nint handle,
        [MarshalAs(UnmanagedType.LPStr)] string name,
        ulong[]? input,
        nuint inputSize,
        [Out] ulong[]? output,
        nuint outputSize,
        out nuint returnSize);

    [DllImport(LibraryName, ExactSpelling = true)]
    private static extern int pawnio_close(nint handle);

    internal static uint Version()
    {
        ThrowOnFailure(pawnio_version(out var version), "pawnio_version");
        return version;
    }

    internal static nint Open()
    {
        ThrowOnFailure(pawnio_open(out var handle), "pawnio_open");
        if (handle == 0) throw new InvalidOperationException("pawnio_open returned a null handle.");
        return handle;
    }

    internal static void Load(nint handle, byte[] blob)
    {
        ThrowOnFailure(pawnio_load(handle, blob, (nuint)blob.Length), "pawnio_load");
    }

    internal static ulong Execute(nint handle, string function, ulong[]? input, int outputCount, out ulong[] output)
    {
        var inputCount = input?.Length ?? 0;
        var outBuffer = outputCount > 0 ? new ulong[outputCount] : null;

        var hr = pawnio_execute(handle, function, input, (nuint)inputCount, outBuffer, (nuint)outputCount, out var written);
        ThrowOnFailure(hr, $"pawnio_execute({function})");

        output = outBuffer ?? Array.Empty<ulong>();
        return (ulong)written;
    }

    internal static void Close(nint handle)
    {
        if (handle == 0) return;
        _ = pawnio_close(handle);
    }

    private static void ThrowOnFailure(int hr, string operation)
    {
        if (hr == S_OK) return;
        throw new InvalidOperationException($"{operation} failed with HRESULT 0x{hr:X8}.");
    }
}
