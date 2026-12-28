using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Winstinct.Core.Updates;

namespace Winstinct.Features.Updates;

/// <summary>Result of inspecting a Windows PE executable's Authenticode digital signature.</summary>
public sealed record AuthenticodeResult(
    bool IsSigned,
    bool IsValid,
    string? PublisherCn,
    uint StatusCode);

/// <summary>
/// Win32 Authenticode (<c>WinVerifyTrust</c> + <c>CryptQueryObject</c>) verification and Inno Setup
/// install-mode detection for Winstinct's in-app updater.
/// </summary>
public static class AuthenticodeVerifier
{
    private const uint ErrorSuccess = 0x00000000;
    private const uint TrustENoSignature = 0x800B0100;
    private const uint TrustESubjectFormUnknown = 0x800B0003;
    private const uint TrustEProviderUnknown = 0x800B0001;

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckChainExcludeRoot = 0x00000080;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    private const uint CertQueryObjectFile = 1;
    private const uint CertQueryContentFlagPkcs7SignedEmbed = 1 << 10;
    private const uint CertQueryFormatFlagBinary = 1 << 1;
    private const string CodeSigningOid = "1.3.6.1.5.5.7.3.3";

    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Detects whether the currently running Winstinct was installed via Inno Setup or extracted as a portable archive.</summary>
    public static UpdateInstallMode DetectCurrentInstallMode()
    {
        var baseDir = AppContext.BaseDirectory;
        var hasUninstaller = !string.IsNullOrWhiteSpace(baseDir)
            && File.Exists(Path.Combine(baseDir, "unins000.exe"));

        return UpdateInstallerPolicy.ClassifyInstallDirectory(
            baseDir,
            hasUninstaller,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    }

    /// <summary>Verifies the Authenticode digital signature of <paramref name="filePath"/> using Windows trust policy.</summary>
    public static AuthenticodeResult VerifyFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new AuthenticodeResult(IsSigned: false, IsValid: false, PublisherCn: null, StatusCode: TrustENoSignature);
        }

        var fullPath = Path.GetFullPath(filePath);
        var status = RunWinVerifyTrust(fullPath);
        if (status is TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown)
        {
            return new AuthenticodeResult(IsSigned: false, IsValid: false, PublisherCn: null, StatusCode: status);
        }

        var publisherCn = TryReadPublisherCn(fullPath);
        return new AuthenticodeResult(
            IsSigned: true,
            IsValid: status == ErrorSuccess,
            PublisherCn: publisherCn,
            StatusCode: status);
    }

    private static uint RunWinVerifyTrust(string fullPath)
    {
        var pathPtr = Marshal.StringToCoTaskMemUni(fullPath);
        var fileInfoPtr = IntPtr.Zero;
        try
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = pathPtr,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero,
            };

            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeWholeChain,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPtr,
                dwStateAction = WtdStateActionVerify,
                dwProvFlags = WtdRevocationCheckChainExcludeRoot | WtdCacheOnlyUrlRetrieval,
            };

            var action = ActionGenericVerifyV2;
            var status = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            // Always close WVT state handle to prevent leaks.
            data.dwStateAction = WtdStateActionClose;
            _ = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            return status;
        }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (pathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(pathPtr);
        }
    }

    private static string? TryReadPublisherCn(string fullPath)
    {
        var hStore = IntPtr.Zero;
        var hMsg = IntPtr.Zero;
        try
        {
            if (!CryptQueryObject(
                CertQueryObjectFile,
                fullPath,
                CertQueryContentFlagPkcs7SignedEmbed,
                CertQueryFormatFlagBinary,
                0,
                out _,
                out _,
                out _,
                out hStore,
                out hMsg,
                IntPtr.Zero))
            {
                return null;
            }

            if (hStore == IntPtr.Zero) return null;

            using var store = new X509Store(hStore);
            var certs = store.Certificates;
            try
            {
                string? fallbackCn = null;
                foreach (var cert in certs)
                {
                    var isCa = false;
                    var hasCodeSigning = false;
                    foreach (var ext in cert.Extensions)
                    {
                        if (ext is X509BasicConstraintsExtension bc && bc.CertificateAuthority)
                        {
                            isCa = true;
                        }
                        else if (ext is X509EnhancedKeyUsageExtension eku)
                        {
                            foreach (var oid in eku.EnhancedKeyUsages)
                            {
                                if (string.Equals(oid.Value, CodeSigningOid, StringComparison.Ordinal))
                                {
                                    hasCodeSigning = true;
                                    break;
                                }
                            }
                        }
                    }

                    var cn = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
                    if (string.IsNullOrWhiteSpace(cn)) continue;

                    if (!isCa && hasCodeSigning) return cn;
                    if (!isCa && fallbackCn is null) fallbackCn = cn;
                }

                return fallbackCn;
            }
            finally
            {
                foreach (var cert in certs) cert.Dispose();
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hMsg != IntPtr.Zero) _ = CryptMsgClose(hMsg);
            if (hStore != IntPtr.Zero) _ = CertCloseStore(hStore, 0);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptQueryObject(
        uint dwObjectType,
        [MarshalAs(UnmanagedType.LPWStr)] string pvObject,
        uint dwExpectedContentTypeFlags,
        uint dwExpectedFormatTypeFlags,
        uint dwFlags,
        out uint pdwMsgAndCertEncodingType,
        out uint pdwContentType,
        out uint pdwFormatType,
        out IntPtr phCertStore,
        out IntPtr phMsg,
        IntPtr ppvContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertCloseStore(IntPtr hCertStore, uint dwFlags);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptMsgClose(IntPtr hCryptMsg);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
