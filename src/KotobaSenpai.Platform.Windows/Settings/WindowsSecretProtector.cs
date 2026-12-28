using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace KotobaSenpai.Platform.Windows.Settings;

/// <summary>Encrypts and decrypts sensitive settings values persisted in <c>settings.json</c>.</summary>
internal interface ISecretValueProtector
{
    string Protect(string key, string plaintext);
    bool TryUnprotect(string key, string protectedValue, out string? plaintext);
    bool IsProtectedFormat(string value);
}

/// <summary>
/// Windows DPAPI protector scoped to the current user profile with key-bound additional entropy.
/// Values are encoded as <c>dpapi:v1:&lt;base64&gt;</c>.
/// </summary>
internal sealed class WindowsDpapiSecretProtector : ISecretValueProtector
{
    internal const string Prefix = "dpapi:v1:";
    private const uint CryptProtectUiForbidden = 0x01;
    private const string EntropyDomain = "KotobaSenpai.Settings.v1:";

    internal static readonly WindowsDpapiSecretProtector Instance = new();

    private WindowsDpapiSecretProtector() { }

    public bool IsProtectedFormat(string value)
        => value.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string key, string plaintext)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(plaintext);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var entropyBytes = Encoding.UTF8.GetBytes(EntropyDomain + key);
        var inputHandle = default(GCHandle);
        var entropyHandle = default(GCHandle);
        var outputBlob = default(DataBlob);

        try
        {
            inputHandle = GCHandle.Alloc(plaintextBytes, GCHandleType.Pinned);
            entropyHandle = GCHandle.Alloc(entropyBytes, GCHandleType.Pinned);
            var inputBlob = new DataBlob
            {
                Size = plaintextBytes.Length,
                Data = plaintextBytes.Length > 0 ? inputHandle.AddrOfPinnedObject() : nint.Zero,
            };
            var entropyBlob = new DataBlob
            {
                Size = entropyBytes.Length,
                Data = entropyBytes.Length > 0 ? entropyHandle.AddrOfPinnedObject() : nint.Zero,
            };

            if (!Native.CryptProtectData(
                    ref inputBlob,
                    null,
                    ref entropyBlob,
                    nint.Zero,
                    nint.Zero,
                    CryptProtectUiForbidden,
                    out outputBlob))
            {
                var error = Marshal.GetLastWin32Error();
                throw new CryptographicException($"Failed to protect setting '{key}' with Windows DPAPI (error {error}).");
            }

            if (outputBlob.Data == nint.Zero || outputBlob.Size <= 0)
                throw new CryptographicException($"Windows DPAPI returned an empty payload while protecting setting '{key}'.");

            var protectedBytes = new byte[outputBlob.Size];
            Marshal.Copy(outputBlob.Data, protectedBytes, 0, outputBlob.Size);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            if (outputBlob.Data != nint.Zero)
                Native.LocalFree(outputBlob.Data);
            if (inputHandle.IsAllocated)
                inputHandle.Free();
            if (entropyHandle.IsAllocated)
                entropyHandle.Free();
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public bool TryUnprotect(string key, string protectedValue, out string? plaintext)
    {
        ArgumentNullException.ThrowIfNull(key);
        plaintext = null;
        if (protectedValue is null || !IsProtectedFormat(protectedValue))
            return false;

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (protectedBytes.Length == 0)
            return false;

        var entropyBytes = Encoding.UTF8.GetBytes(EntropyDomain + key);
        var inputHandle = default(GCHandle);
        var entropyHandle = default(GCHandle);
        var outputBlob = default(DataBlob);
        byte[]? plaintextBytes = null;

        try
        {
            inputHandle = GCHandle.Alloc(protectedBytes, GCHandleType.Pinned);
            entropyHandle = GCHandle.Alloc(entropyBytes, GCHandleType.Pinned);
            var inputBlob = new DataBlob
            {
                Size = protectedBytes.Length,
                Data = inputHandle.AddrOfPinnedObject(),
            };
            var entropyBlob = new DataBlob
            {
                Size = entropyBytes.Length,
                Data = entropyHandle.AddrOfPinnedObject(),
            };

            if (!Native.CryptUnprotectData(
                    ref inputBlob,
                    nint.Zero,
                    ref entropyBlob,
                    nint.Zero,
                    nint.Zero,
                    CryptProtectUiForbidden,
                    out outputBlob))
            {
                _ = new Win32Exception(Marshal.GetLastWin32Error());
                return false;
            }

            if (outputBlob.Data == nint.Zero || outputBlob.Size < 0)
                return false;

            plaintextBytes = new byte[outputBlob.Size];
            if (outputBlob.Size > 0)
                Marshal.Copy(outputBlob.Data, plaintextBytes, 0, outputBlob.Size);
            plaintext = Encoding.UTF8.GetString(plaintextBytes);
            return true;
        }
        finally
        {
            if (plaintextBytes is not null)
                CryptographicOperations.ZeroMemory(plaintextBytes);
            if (outputBlob.Data != nint.Zero)
                Native.LocalFree(outputBlob.Data);
            if (inputHandle.IsAllocated)
                inputHandle.Free();
            if (entropyHandle.IsAllocated)
                entropyHandle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public nint Data;
    }

    private static class Native
    {
        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptProtectData(
            ref DataBlob dataIn,
            string? dataDescription,
            ref DataBlob optionalEntropy,
            nint reserved,
            nint promptStruct,
            uint flags,
            out DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptUnprotectData(
            ref DataBlob dataIn,
            nint dataDescription,
            ref DataBlob optionalEntropy,
            nint reserved,
            nint promptStruct,
            uint flags,
            out DataBlob dataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern nint LocalFree(nint memory);
    }
}
