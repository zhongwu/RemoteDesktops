using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteDesktops.Services;

/// <summary>
/// Encrypts and decrypts secrets using Windows DPAPI (CurrentUser scope) via crypt32.dll.
/// </summary>
public static class EncryptionService
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RemoteDesktops.DPAPI.v1");

    public static string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;

        byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
        byte[] cipherBytes = Protect(plainBytes, Entropy);
        return Convert.ToBase64String(cipherBytes);
    }

    /// <summary>
    /// Attempts to decrypt a DPAPI-protected value. Returns false (instead of an empty
    /// string) when the data cannot be decrypted, e.g. it was saved by another Windows
    /// user or on another machine, so callers never mistake a failure for an empty password.
    /// </summary>
    public static bool TryDecrypt(string? cipherBase64, out string plainText)
    {
        plainText = string.Empty;
        if (string.IsNullOrWhiteSpace(cipherBase64))
            return false;

        try
        {
            byte[] cipherBytes = Convert.FromBase64String(cipherBase64);
            byte[] plainBytes = Unprotect(cipherBytes, Entropy);
            plainText = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] Protect(byte[] data, byte[] entropy)
    {
        DATA_BLOB inputBlob = default;
        DATA_BLOB entropyBlob = default;
        DATA_BLOB outputBlob = default;

        try
        {
            inputBlob = CreateBlob(data);
            entropyBlob = CreateBlob(entropy);

            bool ok = CryptProtectData(
                ref inputBlob,
                null,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                0, // CurrentUser scope
                out outputBlob);

            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            byte[] result = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, result, 0, outputBlob.cbData);
            return result;
        }
        finally
        {
            FreeBlob(inputBlob);
            FreeBlob(entropyBlob);
            if (outputBlob.pbData != IntPtr.Zero)
                LocalFree(outputBlob.pbData);
        }
    }

    private static byte[] Unprotect(byte[] data, byte[] entropy)
    {
        DATA_BLOB inputBlob = default;
        DATA_BLOB entropyBlob = default;
        DATA_BLOB outputBlob = default;

        try
        {
            inputBlob = CreateBlob(data);
            entropyBlob = CreateBlob(entropy);

            bool ok = CryptUnprotectData(
                ref inputBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                out outputBlob);

            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            byte[] result = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, result, 0, outputBlob.cbData);
            return result;
        }
        finally
        {
            FreeBlob(inputBlob);
            FreeBlob(entropyBlob);
            if (outputBlob.pbData != IntPtr.Zero)
                LocalFree(outputBlob.pbData);
        }
    }

    private static DATA_BLOB CreateBlob(byte[] bytes)
    {
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeBlob(DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero)
            Marshal.FreeHGlobal(blob.pbData);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
