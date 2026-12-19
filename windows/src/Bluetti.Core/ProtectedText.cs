// SPDX-License-Identifier: GPL-2.0-or-later
// Keeps a password in settings.json encrypted for the Windows user (DPAPI), so the
// file alone doesn't give it away. New in the Windows port.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Bluetti.Core;

[SupportedOSPlatform("windows")]
public static class ProtectedText
{
    // Ties the encrypted text to this app's use of it.
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PowerMonitor MQTT password");
    const int UiForbidden = 0x1;

    /// <summary>The text encrypted for the current Windows user, as base64.</summary>
    public static string Protect(string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        try
        {
            return Convert.ToBase64String(Run(plain, protect: true));
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    /// <summary>The text back, or null if it can't be read (another user, another PC, or not ours).</summary>
    public static string? Unprotect(string? protectedText)
    {
        if (string.IsNullOrEmpty(protectedText)) return null;
        try
        {
            return Encoding.UTF8.GetString(Run(Convert.FromBase64String(protectedText), protect: false));
        }
        catch (Exception e) when (e is FormatException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    static byte[] Run(byte[] data, bool protect)
    {
        var dataPin = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyPin = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        Blob output = default;
        try
        {
            var input = new Blob { Size = data.Length, Data = dataPin.AddrOfPinnedObject() };
            var entropy = new Blob { Size = Entropy.Length, Data = entropyPin.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref input, null, ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            dataPin.Free();
            entropyPin.Free();
            if (output.Data != IntPtr.Zero)
            {
                // Wipe the plain copy Windows made before handing the memory back.
                Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob dataIn, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr mem);
}
