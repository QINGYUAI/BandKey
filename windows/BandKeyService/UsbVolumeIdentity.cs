using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BandKeyService;

public sealed record UsbVolume(string RootPath, string VolumeGuid);

public sealed record UsbVolumeDetails(
    UsbVolume Volume,
    uint VolumeSerial,
    string VolumeLabel,
    string? DiskSerial);

public interface IUsbVolumeSource
{
    IReadOnlyList<UsbVolume> Enumerate();
    UsbVolume? FindByRoot(string driveRoot);
    UsbVolumeDetails Describe(UsbVolume volume);
}

public static class UsbVolumeIdentity
{
    private const int MaxDiskSerialLength = 64;

    private static readonly string[] PlaceholderSerials =
    {
        "N/A", "NA", "NONE", "UNKNOWN", "DEFAULT", "USB", "DISK", "STORAGE"
    };

    public static string NormalizeDiskSerial(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var nul = raw.IndexOf('\0');
        if (nul >= 0)
        {
            raw = raw[..nul];
        }

        var normalized = raw.Trim();
        if (normalized.Length > MaxDiskSerialLength)
        {
            normalized = normalized[..MaxDiskSerialLength].TrimEnd();
        }

        return normalized;
    }

    public static bool IsUsableDiskSerial(string? raw)
    {
        var serial = NormalizeDiskSerial(raw);
        if (serial.Length < 4 || serial.Length > MaxDiskSerialLength)
        {
            return false;
        }

        if (!serial.Any(char.IsLetterOrDigit))
        {
            return false;
        }

        if (serial.All(c => c == serial[0]))
        {
            return false;
        }

        if (serial.All(c => c == '0' || char.IsWhiteSpace(c)))
        {
            return false;
        }

        foreach (var placeholder in PlaceholderSerials)
        {
            if (string.Equals(serial, placeholder, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsUsbVolumeSource : IUsbVolumeSource
{
    private const uint IoctlStorageGetDeviceNumber = 0x002D1080;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDescriptorSerialNumberOffset = 24;
    private const int MaxStorageDescriptorBytes = 4096;
    private const int MaxDiskSerialBytes = 64;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    public IReadOnlyList<UsbVolume> Enumerate()
    {
        var volumes = new List<UsbVolume>();
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch
        {
            return volumes;
        }

        foreach (var drive in drives)
        {
            try
            {
                if (drive.DriveType != DriveType.Removable || !drive.IsReady)
                {
                    continue;
                }

                var rootPath = NormalizeRoot(drive.RootDirectory.FullName);
                var volumeGuid = TryGetVolumeGuid(rootPath);
                if (volumeGuid is null)
                {
                    continue;
                }

                volumes.Add(new UsbVolume(rootPath, volumeGuid));
            }
            catch
            {
                // 单个卷枚举失败时跳过，不影响其他卷
            }
        }

        return volumes;
    }

    public UsbVolume? FindByRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return null;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(driveRoot));
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            var rootPath = NormalizeRoot(root);
            var drive = new DriveInfo(rootPath);
            if (drive.DriveType != DriveType.Removable || !drive.IsReady)
            {
                return null;
            }

            var volumeGuid = TryGetVolumeGuid(rootPath);
            return volumeGuid is null ? null : new UsbVolume(rootPath, volumeGuid);
        }
        catch
        {
            return null;
        }
    }

    public UsbVolumeDetails Describe(UsbVolume volume)
    {
        var serial = 0u;
        var label = string.Empty;
        try
        {
            var labelBuffer = new StringBuilder(261);
            if (GetVolumeInformationW(
                    volume.RootPath,
                    labelBuffer,
                    (uint)labelBuffer.Capacity,
                    out var volumeSerial,
                    out _,
                    out _,
                    null,
                    0))
            {
                serial = volumeSerial;
                label = labelBuffer.ToString();
            }
        }
        catch
        {
            // 卷信息读取失败时保留空值，轮询路径不抛出
        }

        return new UsbVolumeDetails(volume, serial, label, TryReadDiskSerial(volume));
    }

    private static string NormalizeRoot(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return Path.EndsInDirectorySeparator(fullPath)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
    }

    private static string? TryGetVolumeGuid(string rootPath)
    {
        try
        {
            var buffer = new StringBuilder(1024);
            return GetVolumeNameForVolumeMountPointW(rootPath, buffer, (uint)buffer.Capacity)
                ? buffer.ToString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadDiskSerial(UsbVolume volume)
    {
        try
        {
            var deviceNumber = TryGetDeviceNumber(volume);
            if (deviceNumber is null)
            {
                return null;
            }

            using var handle = CreateFileW(
                @"\\.\PhysicalDrive" + deviceNumber.Value,
                0,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return null;
            }

            var query = new byte[12];
            var output = Marshal.AllocHGlobal(MaxStorageDescriptorBytes);
            try
            {
                if (!DeviceIoControl(
                        handle,
                        IoctlStorageQueryProperty,
                        query,
                        (uint)query.Length,
                        output,
                        MaxStorageDescriptorBytes,
                        out var returned,
                        IntPtr.Zero) ||
                    returned < (uint)(StorageDescriptorSerialNumberOffset + sizeof(int)))
                {
                    return null;
                }

                var serialOffset = Marshal.ReadInt32(output, StorageDescriptorSerialNumberOffset);
                if (serialOffset <= 0 || serialOffset >= (int)returned)
                {
                    return null;
                }

                var serialLength = Math.Min(MaxDiskSerialBytes, (int)returned - serialOffset);
                var bytes = new byte[serialLength];
                Marshal.Copy(IntPtr.Add(output, serialOffset), bytes, 0, serialLength);

                var terminator = Array.IndexOf(bytes, (byte)0);
                if (terminator >= 0)
                {
                    Array.Resize(ref bytes, terminator);
                }

                return UsbVolumeIdentity.NormalizeDiskSerial(Encoding.ASCII.GetString(bytes));
            }
            finally
            {
                Marshal.FreeHGlobal(output);
            }
        }
        catch
        {
            return null;
        }
    }

    private static uint? TryGetDeviceNumber(UsbVolume volume)
    {
        var devicePath = string.IsNullOrWhiteSpace(volume.VolumeGuid)
            ? @"\\.\" + volume.RootPath.TrimEnd(Path.DirectorySeparatorChar)
            : volume.VolumeGuid.TrimEnd(Path.DirectorySeparatorChar);

        using var handle = CreateFileW(
            devicePath,
            0,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        var size = Marshal.SizeOf<StorageDeviceNumber>();
        var output = Marshal.AllocHGlobal(size);
        try
        {
            if (!DeviceIoControl(
                    handle,
                    IoctlStorageGetDeviceNumber,
                    IntPtr.Zero,
                    0,
                    output,
                    (uint)size,
                    out var returned,
                    IntPtr.Zero) ||
                returned < (uint)size)
            {
                return null;
            }

            return Marshal.PtrToStructure<StorageDeviceNumber>(output).DeviceNumber;
        }
        finally
        {
            Marshal.FreeHGlobal(output);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageDeviceNumber
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        [Out] StringBuilder lpszVolumeName,
        uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(
        string lpRootPathName,
        [Out] StringBuilder? lpVolumeNameBuffer,
        uint nVolumeNameSize,
        out uint lpVolumeSerialNumber,
        out uint lpMaximumComponentLength,
        out uint lpFileSystemFlags,
        [Out] StringBuilder? lpFileSystemNameBuffer,
        uint nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
