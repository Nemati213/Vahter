using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vahter.Native;

/// <summary>Память вне кучи .NET. SafeHandle вернёт её, даже если забыли Dispose.</summary>
internal sealed unsafe class NativeBuffer : SafeHandleZeroOrMinusOneIsInvalid
{
    public NativeBuffer(uint size)
        : base(ownsHandle: true)
    {
        SetHandle((nint)NativeMemory.Alloc(size));
        Size = size;
    }

    public uint Size { get; }

    public byte* Pointer => (byte*)handle;

    protected override bool ReleaseHandle()
    {
        NativeMemory.Free((void*)handle);
        return true;
    }
}
