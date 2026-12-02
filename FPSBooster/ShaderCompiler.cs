using System;
using System.Runtime.InteropServices;
using System.Text;

namespace FPSBooster;

/// The one HLSL compile call every GPU probe uses (d3dcompiler_47, optimisation level 3).
internal static unsafe class ShaderCompiler
{
    public static byte[] Compile(string source, string entryPoint, string target)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        IntPtr code = 0, errors = 0;
        try
        {
            int hr;
            fixed (byte* p = bytes) hr = D3DCompile((IntPtr)p, (nuint)bytes.Length, 0, 0, 0, entryPoint, target, 1u << 11, 0, out code, out errors);
            if (hr < 0)
                throw new InvalidOperationException($"HLSL compilation failed for {entryPoint} ({target}): {(errors != 0 ? Encoding.UTF8.GetString(BlobBytes(errors)).TrimEnd('\0', '\r', '\n') : "no diagnostic")} (HRESULT 0x{hr:X8}).");
            return BlobBytes(code);
        }
        finally { if (code != 0) Marshal.Release(code); if (errors != 0) Marshal.Release(errors); }
    }

    static byte[] BlobBytes(IntPtr blob)  // ID3DBlob: slot 3 = GetBufferPointer, slot 4 = GetBufferSize
    {
        void** vtable = *(void***)blob;
        IntPtr data = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vtable[3])(blob);
        nuint size = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)vtable[4])(blob);
        byte[] bytes = new byte[checked((int)size)];
        Marshal.Copy(data, bytes, 0, bytes.Length);
        return bytes;
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    static extern int D3DCompile(IntPtr src, nuint size, IntPtr name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
}
