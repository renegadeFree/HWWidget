using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace HWWidgetNext.Infrastructure;

/// <summary>
/// DPAPI CurrentUser con entropia applicativa. Protegge i segreti da altri utenti e da
/// accesso offline; NON isola da malware in esecuzione nello stesso account (limite noto).
/// </summary>
public static class Dpapi
{
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] Entropy()
    {
        string sid = "";
        try { sid = WindowsIdentity.GetCurrent().User?.Value ?? ""; } catch { }
        return SHA256.HashData(Encoding.UTF8.GetBytes("HWWidgetNext.Secrets.v1|" + sid + "|" + AppPaths.ProductName));
    }

    public static byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var entropy = Entropy();
        IntPtr inPtr = IntPtr.Zero, entropyPtr = IntPtr.Zero, outPtr = IntPtr.Zero;
        try
        {
            inPtr = Marshal.AllocHGlobal(plaintext.Length);
            Marshal.Copy(plaintext, 0, inPtr, plaintext.Length);
            entropyPtr = Marshal.AllocHGlobal(entropy.Length);
            Marshal.Copy(entropy, 0, entropyPtr, entropy.Length);
            var input = new DataBlob { Size = plaintext.Length, Data = inPtr };
            var ent = new DataBlob { Size = entropy.Length, Data = entropyPtr };
            if (!CryptProtectData(ref input, AppPaths.ProductName, ref ent, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out DataBlob output))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI Protect fallito");
            outPtr = output.Data;
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            if (outPtr != IntPtr.Zero) LocalFree(outPtr);
            if (inPtr != IntPtr.Zero)
            {
                // Sovrascrive il plaintext nativo prima di liberarlo.
                for (int i = 0; i < plaintext.Length; i++) Marshal.WriteByte(inPtr, i, 0);
                Marshal.FreeHGlobal(inPtr);
            }
            if (entropyPtr != IntPtr.Zero)
            {
                for (int i = 0; i < entropy.Length; i++) Marshal.WriteByte(entropyPtr, i, 0);
                Marshal.FreeHGlobal(entropyPtr);
            }
        }
    }

    public static byte[] Unprotect(byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        var entropy = Entropy();
        IntPtr inPtr = IntPtr.Zero, entropyPtr = IntPtr.Zero, outPtr = IntPtr.Zero;
        try
        {
            inPtr = Marshal.AllocHGlobal(blob.Length);
            Marshal.Copy(blob, 0, inPtr, blob.Length);
            entropyPtr = Marshal.AllocHGlobal(entropy.Length);
            Marshal.Copy(entropy, 0, entropyPtr, entropy.Length);
            var input = new DataBlob { Size = blob.Length, Data = inPtr };
            var ent = new DataBlob { Size = entropy.Length, Data = entropyPtr };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out DataBlob output))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI Unprotect fallito");
            outPtr = output.Data;
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            for (int i = 0; i < output.Size; i++) Marshal.WriteByte(output.Data, i, 0);
            return result;
        }
        finally
        {
            if (outPtr != IntPtr.Zero) LocalFree(outPtr);
            if (inPtr != IntPtr.Zero) Marshal.FreeHGlobal(inPtr);
            if (entropyPtr != IntPtr.Zero) Marshal.FreeHGlobal(entropyPtr);
        }
    }
}
