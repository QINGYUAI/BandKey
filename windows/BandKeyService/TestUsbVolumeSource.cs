namespace BandKeyService;

public sealed class TestUsbVolumeSource : IUsbVolumeSource
{
    public const string SyntheticVolumeGuid = @"\\?\Volume{00000000-0000-0000-0000-000000000001}\";
    public const uint SyntheticVolumeSerial = 0x12345678;
    public const string SyntheticVolumeLabel = "BANDKEY-TEST";
    public const string SyntheticDiskSerial = "TESTDISK0001";

    private readonly UsbVolume _volume;

    public TestUsbVolumeSource(string rootPath)
    {
        var fullPath = Path.GetFullPath(string.IsNullOrWhiteSpace(rootPath) ? Path.GetTempPath() : rootPath);
        var normalized = Path.EndsInDirectorySeparator(fullPath)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
        _volume = new UsbVolume(normalized, SyntheticVolumeGuid);
    }

    public IReadOnlyList<UsbVolume> Enumerate() => new[] { _volume };

    public UsbVolume? FindByRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(driveRoot);
            var normalized = Path.EndsInDirectorySeparator(fullPath)
                ? fullPath
                : fullPath + Path.DirectorySeparatorChar;
            return string.Equals(normalized, _volume.RootPath, StringComparison.OrdinalIgnoreCase)
                ? _volume
                : null;
        }
        catch
        {
            return null;
        }
    }

    public UsbVolumeDetails Describe(UsbVolume volume) =>
        new(volume, SyntheticVolumeSerial, SyntheticVolumeLabel, SyntheticDiskSerial);
}
