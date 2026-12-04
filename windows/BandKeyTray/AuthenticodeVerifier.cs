using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BandKeyTray;

[SupportedOSPlatform("windows")]
internal static class AuthenticodeVerifier
{
    public const string AllowUnsignedEnvironmentVariable = "BANDKEY_ALLOW_UNSIGNED_UPDATES";

    private const uint TrustENoSignature = 0x800B0100;
    private const uint TrustEProviderUnknown = 0x800B0001;
    private const uint TrustESubjectFormUnknown = 0x800B0003;
    private const uint WtdRevokeWholeChain = 1;

    private static readonly Guid GenericVerifyV2 =
        new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static SignatureVerificationResult Verify(string path)
    {
        var filePath = Marshal.StringToHGlobalUni(path);
        var fileInfo = new WinTrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            pcwszFilePath = filePath
        };

        var fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, fDeleteOld: false);
            var trustData = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,
                fdwRevocationChecks = WtdRevokeWholeChain,
                dwUnionChoice = 1,
                pFile = fileInfoPointer,
                dwStateAction = 0,
                dwProvFlags = 0
            };
            var action = GenericVerifyV2;
            var result = unchecked((uint)WinVerifyTrust(IntPtr.Zero, ref action, ref trustData));
            if (result == 0)
            {
                return new SignatureVerificationResult(true, false, result, "数字签名有效");
            }

            var unsigned = result is TrustENoSignature or TrustEProviderUnknown or TrustESubjectFormUnknown;
            return new SignatureVerificationResult(
                false,
                unsigned,
                result,
                unsigned ? "安装包未签名" : $"数字签名验证失败（0x{result:X8}）");
        }
        catch (Exception ex)
        {
            return new SignatureVerificationResult(
                false,
                false,
                0,
                "无法验证数字签名：" + ex.Message);
        }
        finally
        {
            Marshal.FreeHGlobal(fileInfoPointer);
            Marshal.FreeHGlobal(filePath);
        }
    }

    public static bool UnsignedUpdatesAllowed =>
        string.Equals(
            Environment.GetEnvironmentVariable(AllowUnsignedEnvironmentVariable),
            "1",
            StringComparison.Ordinal);

    public static void RequireTrustedSignature(string path, string context)
    {
        var signature = Verify(path);
        if (signature.IsValid)
        {
            RequireExpectedSigner(path, context);
            return;
        }

        if (signature.IsUnsigned && UnsignedUpdatesAllowed)
        {
            TrayLog.Write(
                $"{context}: unsigned installer accepted because " +
                $"{AllowUnsignedEnvironmentVariable}=1");
            return;
        }

        throw new UpdateCheckException(
            $"{context}未通过 Authenticode 验证：{signature.Message}。已阻止启动安装程序。");
    }

    private static void RequireExpectedSigner(string path, string context)
    {
        var expected = SignerPolicy.ExpectedSignerSha256;
        if (expected.Length != 64 || expected.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new UpdateCheckException(
                "更新验签策略未配置发布者证书 SHA-256 指纹，已阻止启动安装程序。");
        }

        string actual;
        try
        {
            using var certificate = X509Certificate.CreateFromSignedFile(path);
            actual = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
        }
        catch (Exception ex)
        {
            throw new UpdateCheckException(
                $"{context}无法读取签名证书，已阻止启动安装程序。", ex);
        }

        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateCheckException(
                $"{context}签名发布者不匹配，已阻止启动安装程序。");
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int WinVerifyTrust(
        IntPtr hwnd,
        ref Guid actionId,
        ref WinTrustData trustData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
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

internal sealed record SignatureVerificationResult(
    bool IsValid,
    bool IsUnsigned,
    uint ErrorCode,
    string Message);
