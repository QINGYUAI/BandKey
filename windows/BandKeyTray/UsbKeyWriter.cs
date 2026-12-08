using System.Security.Cryptography;
using System.Text.Json;

namespace BandKeyTray;

internal sealed record UsbDriveInfo(
    string RootPath,
    string Label,
    long TotalBytes,
    long FreeBytes);

internal static class UsbKeyWriter
{
    private const string TokenDirectoryName = "BandKey";
    private const string TokenFileName = "usb-key.json";
    private const int SecretBytes = 32;
    private const string DefaultLabel = "可移动磁盘";
    private const string WriteFailed = "该 U 盘不可写或已被 BitLocker 锁定";
    private const string UnsafePath = "U 盘上的目标路径不安全，已停止写入";
    private const string MissingDrive = "未选择 U 盘";
    private const string InvalidDrive = "U 盘路径无效";
    private const string NotDriveRoot = "只能写入 U 盘的根目录";

    public static List<UsbDriveInfo> GetRemovableDrives()
    {
        var drives = new List<UsbDriveInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Removable || !drive.IsReady)
                {
                    continue;
                }

                var label = drive.VolumeLabel;
                drives.Add(new UsbDriveInfo(
                    drive.RootDirectory.FullName,
                    string.IsNullOrWhiteSpace(label) ? DefaultLabel : label,
                    drive.TotalSize,
                    drive.AvailableFreeSpace));
            }
            catch
            {
                // 单个驱动器读取失败时跳过，不影响其余可移动盘
            }
        }

        return drives;
    }

    public static string WriteToken(string driveRoot)
    {
        var root = NormalizeRoot(driveRoot);
        var directory = Path.Combine(root, TokenDirectoryName);
        var tokenPath = Path.Combine(directory, TokenFileName);

        // 属性检查不能以 File.Exists/Directory.Exists 为前提：它们会跟随链接，
        // 悬空链接返回 false 时会跳过检查，随后 FileMode.Create 会写到链接目标。
        EnsureNotReparsePoint(root);
        EnsureNotReparsePoint(directory);
        EnsureNotReparsePoint(tokenPath);

        var keyId = Guid.NewGuid().ToString("N");
        var secret = RandomNumberGenerator.GetBytes(SecretBytes);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            v = 1,
            type = "bandkey-usb-key",
            keyId,
            secret = EncodeBase64Url(secret)
        });

        try
        {
            Directory.CreateDirectory(directory);
            EnsureNotReparsePoint(directory);

            using var stream = new FileStream(
                tokenPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough);
            stream.Write(payload);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidOperationException(WriteFailed, ex);
        }

        return keyId;
    }

    private static string NormalizeRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            throw new InvalidOperationException(MissingDrive);
        }

        string fullPath;
        try
        {
            var candidate = driveRoot.Trim();
            if (candidate.Length == 2
                && char.IsAsciiLetter(candidate[0])
                && candidate[1] == ':')
            {
                candidate += Path.DirectorySeparatorChar;
            }

            fullPath = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException(InvalidDrive, ex);
        }

        var root = Path.EndsInDirectorySeparator(fullPath)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
        if (root.Length != 3
            || !char.IsAsciiLetter(root[0])
            || root[1] != ':'
            || !Path.EndsInDirectorySeparator(root))
        {
            throw new InvalidOperationException(NotDriveRoot);
        }

        return root;
    }

    private static void EnsureNotReparsePoint(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // 目标尚不存在时继续，后续 Directory.CreateDirectory 负责创建
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(WriteFailed, ex);
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(UnsafePath);
        }
    }

    private static string EncodeBase64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
