using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Updates;

namespace KotobaSenpai.Platform.Windows.Updates;

/// <summary>
/// Embedded trust root for application updates, independent of the GitHub release API JSON.
/// </summary>
internal sealed record UpdateTrustPolicy(
    IReadOnlyDictionary<string, string> TrustedPublicKeysPem,
    IReadOnlySet<string>? TrustedAuthenticodeThumbprints = null)
{
    public bool HasTrustedSigningKeys => TrustedPublicKeysPem.Count > 0;
    public bool RequireAuthenticode => TrustedAuthenticodeThumbprints is { Count: > 0 };

    /// <summary>
    /// Pinned offline ECDSA P-256 public keys generated via <c>scripts/New-UpdateSigningKey.ps1</c>
    /// (and optional Authenticode certificate SHA-256 thumbprints).
    /// </summary>
    public static UpdateTrustPolicy Production { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a2c90ce77d1d96a7"] = """
                -----BEGIN PUBLIC KEY-----
                MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEjKuQtCCtssiL8VpaAwZlBwkhw9d0
                1mL+qJcdUHHpfseyPqVXvxt31ODkVTIi00f882AgxO5rJ7fnr+eKovVbSg==
                -----END PUBLIC KEY-----
                """,
        },
        new HashSet<string>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>Verifies an installer's embedded Windows Authenticode signature against pinned SHA-256 certificate thumbprints.</summary>
internal interface IAuthenticodeVerifier
{
    bool TryVerify(string filePath, IReadOnlySet<string> trustedThumbprints, out string? failureReason);
}

internal sealed class WindowsAuthenticodeVerifier : IAuthenticodeVerifier
{
    private static readonly Guid ActionGenericVerifyV2 = new("00aac56b-cd44-11d0-8cc2-00c04fc295ee");

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;

    private const uint CertQueryObjectFile = 1;
    private const uint CertQueryContentFlagPkcs7SignedEmbed = 0x400;
    private const uint CertQueryFormatFlagBinary = 0x2;
    private const uint CmsgSignerInfoParam = 6;

    internal static readonly WindowsAuthenticodeVerifier Instance = new();

    private WindowsAuthenticodeVerifier() { }

    public bool TryVerify(string filePath, IReadOnlySet<string> trustedThumbprints, out string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            failureReason = "The installer file does not exist.";
            return false;
        }
        if (trustedThumbprints.Count == 0)
        {
            failureReason = "No trusted Authenticode certificate thumbprints are configured.";
            return false;
        }

        var fileInfo = new WinTrustFileInfo
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = filePath,
        };
        var fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var trustData = new WinTrustData
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
            UiChoice = WtdUiNone,
            RevocationChecks = WtdRevokeWholeChain,
            UnionChoice = WtdChoiceFile,
            InfoStruct = fileInfoPointer,
            StateAction = WtdStateActionVerify,
        };
        var action = ActionGenericVerifyV2;
        var verifyResult = -1;
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, fDeleteOld: false);
            verifyResult = Native.WinVerifyTrust(nint.Zero, ref action, ref trustData);
        }
        finally
        {
            trustData.StateAction = WtdStateActionClose;
            _ = Native.WinVerifyTrust(nint.Zero, ref action, ref trustData);
            Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPointer);
            Marshal.FreeHGlobal(fileInfoPointer);
        }

        if (verifyResult != 0)
        {
            failureReason = $"WinVerifyTrust failed with status 0x{verifyResult:X8}.";
            return false;
        }

        if (!TryReadSignerThumbprintSha256(filePath, out var thumbprint, out failureReason))
            return false;

        if (!trustedThumbprints.Contains(thumbprint!))
        {
            failureReason = $"Signer certificate thumbprint '{thumbprint}' is not pinned as trusted.";
            return false;
        }

        failureReason = null;
        return true;
    }

    private static bool TryReadSignerThumbprintSha256(string filePath, out string? thumbprint, out string? failureReason)
    {
        thumbprint = null;
        nint certStore = nint.Zero;
        nint cryptMsg = nint.Zero;
        nint signerInfoBuffer = nint.Zero;
        nint certContext = nint.Zero;
        try
        {
            if (!Native.CryptQueryObject(
                    CertQueryObjectFile,
                    filePath,
                    CertQueryContentFlagPkcs7SignedEmbed,
                    CertQueryFormatFlagBinary,
                    0,
                    out _,
                    out _,
                    out _,
                    out certStore,
                    out cryptMsg,
                    out _))
            {
                failureReason = $"CryptQueryObject failed with error {Marshal.GetLastWin32Error()}.";
                return false;
            }

            uint signerInfoSize = 0;
            if (!Native.CryptMsgGetParam(cryptMsg, CmsgSignerInfoParam, 0, nint.Zero, ref signerInfoSize)
                || signerInfoSize < (uint)Marshal.SizeOf<CmsgSignerInfoHeader>())
            {
                failureReason = $"CryptMsgGetParam size query failed with error {Marshal.GetLastWin32Error()}.";
                return false;
            }

            signerInfoBuffer = Marshal.AllocHGlobal((int)signerInfoSize);
            if (!Native.CryptMsgGetParam(cryptMsg, CmsgSignerInfoParam, 0, signerInfoBuffer, ref signerInfoSize))
            {
                failureReason = $"CryptMsgGetParam failed with error {Marshal.GetLastWin32Error()}.";
                return false;
            }

            var signerInfo = Marshal.PtrToStructure<CmsgSignerInfoHeader>(signerInfoBuffer);
            var issuerBytes = ReadBlob(signerInfo.Issuer);
            var serialBytes = ReadBlob(signerInfo.SerialNumber);
            if (issuerBytes.Length == 0 || serialBytes.Length == 0)
            {
                failureReason = "Embedded Authenticode signer info is missing issuer or serial number.";
                return false;
            }

            while ((certContext = Native.CertEnumCertificatesInStore(certStore, certContext)) != nint.Zero)
            {
                var context = Marshal.PtrToStructure<CertContext>(certContext);
                if (context.EncodedCert == nint.Zero || context.EncodedCertSize == 0)
                    continue;
                var encoded = new byte[context.EncodedCertSize];
                Marshal.Copy(context.EncodedCert, encoded, 0, encoded.Length);
                using var cert = X509CertificateLoader.LoadCertificate(encoded);
                if (cert.IssuerName.RawData.SequenceEqual(issuerBytes)
                    && cert.GetSerialNumber().SequenceEqual(serialBytes))
                {
                    thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
                    failureReason = null;
                    return true;
                }
            }

            failureReason = "Could not locate the Authenticode leaf signer certificate in the embedded store.";
            return false;
        }
        finally
        {
            if (certContext != nint.Zero)
                Native.CertFreeCertificateContext(certContext);
            if (signerInfoBuffer != nint.Zero)
                Marshal.FreeHGlobal(signerInfoBuffer);
            if (cryptMsg != nint.Zero)
                Native.CryptMsgClose(cryptMsg);
            if (certStore != nint.Zero)
                Native.CertCloseStore(certStore, 0);
        }
    }

    private static byte[] ReadBlob(CryptoApiBlob blob)
    {
        if (blob.Data == nint.Zero || blob.Size == 0)
            return [];
        var result = new byte[blob.Size];
        Marshal.Copy(blob.Data, result, 0, result.Length);
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public string FilePath;
        public nint FileHandle;
        public nint KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint StructSize;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public nint InfoStruct;
        public uint StateAction;
        public nint StateData;
        public nint UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CryptoApiBlob
    {
        public uint Size;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CmsgSignerInfoHeader
    {
        public uint Version;
        public CryptoApiBlob Issuer;
        public CryptoApiBlob SerialNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CertContext
    {
        public uint CertEncodingType;
        public nint EncodedCert;
        public uint EncodedCertSize;
        public nint CertInfo;
        public nint CertStore;
    }

    private static class Native
    {
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        internal static extern int WinVerifyTrust(nint windowHandle, ref Guid actionId, ref WinTrustData trustData);

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptQueryObject(
            uint objectType,
            string filePath,
            uint expectedContentTypeFlags,
            uint expectedFormatTypeFlags,
            uint flags,
            out uint msgAndCertEncodingType,
            out uint contentType,
            out uint formatType,
            out nint certStore,
            out nint cryptMsg,
            out nint context);

        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptMsgGetParam(
            nint cryptMsg,
            uint paramType,
            uint index,
            nint data,
            ref uint dataSize);

        [DllImport("crypt32.dll")]
        internal static extern nint CertEnumCertificatesInStore(nint certStore, nint previousCertContext);

        [DllImport("crypt32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CertFreeCertificateContext(nint certContext);

        [DllImport("crypt32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptMsgClose(nint cryptMsg);

        [DllImport("crypt32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CertCloseStore(nint certStore, uint flags);
    }
}

/// <summary>Verifies detached ECDSA P-256 signatures and optional Authenticode signatures for downloaded updates.</summary>
internal sealed class UpdateSignatureVerifier
{
    internal const string SignatureFormat = "kotobasenpai-update-sig-v1";
    internal const string SignatureAlgorithm = "ecdsa-p256-sha256";
    internal const long MaxSignatureFileBytes = 16 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly UpdateTrustPolicy _policy;
    private readonly IAuthenticodeVerifier _authenticodeVerifier;

    internal static UpdateSignatureVerifier Default { get; } = new(UpdateTrustPolicy.Production);

    internal UpdateSignatureVerifier(UpdateTrustPolicy policy, IAuthenticodeVerifier? authenticodeVerifier = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _authenticodeVerifier = authenticodeVerifier ?? WindowsAuthenticodeVerifier.Instance;
    }

    internal bool IsConfigured => _policy.HasTrustedSigningKeys;

    internal static string ComputeKeyId(byte[] subjectPublicKeyInfo)
    {
        ArgumentNullException.ThrowIfNull(subjectPublicKeyInfo);
        return Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo))[..16];
    }

    internal static byte[] BuildSignedPayload(AppRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        var payload = string.Join('\n',
            "kotobasenpai-update-v1",
            $"tag={release.Tag}",
            $"version={release.Version.ToString(3)}",
            $"file={release.InstallerName}",
            $"size={release.Size.ToString(CultureInfo.InvariantCulture)}",
            $"sha256={release.Sha256.ToLowerInvariant()}") + "\n";
        return Utf8NoBom.GetBytes(payload);
    }

    internal static string CreateDetachedSignatureJson(AppRelease release, ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(privateKey);

        var payload = BuildSignedPayload(release);
        return CreateDetachedEnvelopeJson(payload, privateKey);
    }

    /// <summary>
    /// Creates a detached ECDSA P-256 signature envelope over a domain-separated payload
    /// (<paramref name="domainPrefix"/> UTF-8 bytes immediately followed by <paramref name="payload"/>).
    /// </summary>
    internal static string CreateDetachedPayloadSignatureJson(byte[] payload, ECDsa privateKey, string domainPrefix)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentException.ThrowIfNullOrEmpty(domainPrefix);

        var framed = CombineDomainPayload(domainPrefix, payload);
        return CreateDetachedEnvelopeJson(framed, privateKey);
    }

    internal void VerifyDetachedSignature(AppRelease release, string signatureJson)
    {
        ArgumentNullException.ThrowIfNull(release);
        var payload = BuildSignedPayload(release);
        if (!TryVerifyEnvelope(payload, signatureJson, out var failureReason))
            throw new AppUpdateException(ErrorCodes.AppUpdateVerificationFailed, failureReason);
    }

    /// <summary>
    /// Verifies a detached ECDSA P-256 signature envelope over a domain-separated payload against the configured
    /// trust policy. Throws <see cref="CryptographicException"/> on any validation or signature failure.
    /// </summary>
    internal void VerifyDetachedPayloadSignature(byte[] payload, string signatureJson, string domainPrefix)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrEmpty(domainPrefix);

        var framed = CombineDomainPayload(domainPrefix, payload);
        if (!TryVerifyEnvelope(framed, signatureJson, out var failureReason))
            throw new CryptographicException(failureReason);
    }

    private static string CreateDetachedEnvelopeJson(byte[] payload, ECDsa privateKey)
    {
        var signature = privateKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var keyId = ComputeKeyId(privateKey.ExportSubjectPublicKeyInfo());
        return JsonSerializer.Serialize(new SignatureEnvelope(
            SignatureFormat,
            SignatureAlgorithm,
            keyId,
            Convert.ToBase64String(signature)));
    }

    private static byte[] CombineDomainPayload(string domainPrefix, byte[] payload)
    {
        var prefixBytes = Utf8NoBom.GetBytes(domainPrefix);
        var framed = new byte[prefixBytes.Length + payload.Length];
        Buffer.BlockCopy(prefixBytes, 0, framed, 0, prefixBytes.Length);
        Buffer.BlockCopy(payload, 0, framed, prefixBytes.Length, payload.Length);
        return framed;
    }

    private bool TryVerifyEnvelope(byte[] payload, string signatureJson, out string failureReason)
    {
        if (!_policy.HasTrustedSigningKeys)
        {
            failureReason = "No trusted signing keys are configured in this build.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(signatureJson) || Utf8NoBom.GetByteCount(signatureJson) > MaxSignatureFileBytes)
        {
            failureReason = "The detached signature is empty or exceeds the maximum allowed size.";
            return false;
        }

        SignatureEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<SignatureEnvelope>(signatureJson);
        }
        catch (JsonException)
        {
            failureReason = "The detached signature JSON is invalid.";
            return false;
        }

        if (envelope is null
            || !string.Equals(envelope.Format, SignatureFormat, StringComparison.Ordinal)
            || !string.Equals(envelope.Algorithm, SignatureAlgorithm, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(envelope.KeyId)
            || string.IsNullOrWhiteSpace(envelope.Signature))
        {
            failureReason = "The detached signature envelope is missing required fields or uses an unsupported format.";
            return false;
        }

        if (!_policy.TrustedPublicKeysPem.TryGetValue(envelope.KeyId, out var publicKeyPem))
        {
            failureReason = $"The signature key id '{envelope.KeyId}' is not trusted.";
            return false;
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(envelope.Signature);
        }
        catch (FormatException)
        {
            failureReason = "The detached signature is not valid Base64.";
            return false;
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            if (!ecdsa.VerifyData(payload, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                failureReason = "The detached signature did not verify against the signed payload.";
                return false;
            }
        }
        catch (CryptographicException)
        {
            failureReason = "The detached signature could not be verified.";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    internal void VerifyAuthenticodeIfRequired(string installerPath)
    {
        if (!_policy.RequireAuthenticode)
            return;
        if (!_authenticodeVerifier.TryVerify(installerPath, _policy.TrustedAuthenticodeThumbprints!, out var reason))
            throw new AppUpdateException(ErrorCodes.AppUpdateVerificationFailed,
                $"The installer Authenticode signature failed verification: {reason}");
    }

    private sealed record SignatureEnvelope(
        [property: JsonPropertyName("format")] string? Format,
        [property: JsonPropertyName("algorithm")] string? Algorithm,
        [property: JsonPropertyName("keyId")] string? KeyId,
        [property: JsonPropertyName("signature")] string? Signature);
}
