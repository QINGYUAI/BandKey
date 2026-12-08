namespace BandKeyTray;

internal sealed record PairingInfo(
    string DeviceName,
    string Pin,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string? ServerFingerprint = null);

internal sealed record PairingModeState(bool Success, DateTimeOffset? ExpiresAt, string Error);

internal sealed record DeviceInfo(
    string DeviceId,
    string Name,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastPairedAt = null,
    bool InstallIdBound = false);

internal sealed record UsbKeyInfo(
    string KeyId,
    string Name,
    string VolumeLabel,
    string? DriveLetter,
    bool Present,
    bool DiskSerialBound,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt);

internal sealed record UsbKeyCheckInfo(
    bool Ok,
    bool Bound,
    string? KeyId,
    string? Name,
    bool HasTokenFile,
    string? DriveLetter,
    string? VolumeLabel,
    string? Error);

internal sealed record UsbKeyRegistration(bool Success, string Error, UsbKeyInfo? Key);

internal sealed record ServiceStatus(
    bool Ready,
    bool CredentialSet,
    bool CredentialRejected,
    int PairedCount,
    bool CredentialProviderConnected,
    bool LanTcpListening,
    bool LanUdpListening,
    int LanTcpPort,
    int LanUdpPort,
    string? LastUnlockMethod,
    string? NfcKeyHint,
    long? NfcLastUsedAt,
    int UsbKeyCount,
    bool DevMode);

internal sealed record ServiceSnapshot(ServiceStatus? Status, PairingInfo? Pairing);

internal sealed class ServiceApi
{
    public Task<bool> IsOnlineAsync() => TrayPipeClient.IsServiceOnlineAsync();

    public Task<ServiceSnapshot?> GetSnapshotAsync(TimeSpan? timeout = null)
        => TrayPipeClient.GetSnapshotAsync(timeout);

    public Task<ServiceStatus?> GetStatusAsync() => TrayPipeClient.GetStatusAsync();

    public Task<PairingInfo?> GetPairingAsync() => TrayPipeClient.GetPairingAsync();

    public Task<PairingModeState> OpenPairingAsync() => TrayPipeClient.OpenPairingAsync();

    public Task<List<DeviceInfo>> GetDevicesAsync() => TrayPipeClient.GetDevicesAsync();

    public Task DeleteDeviceAsync(string deviceId) => TrayPipeClient.DeleteDeviceAsync(deviceId);

    public Task<List<UsbKeyInfo>> GetUsbKeysAsync() => TrayPipeClient.GetUsbKeysAsync();

    public Task<UsbKeyCheckInfo> CheckUsbKeyAsync(string driveRoot)
        => TrayPipeClient.CheckUsbKeyAsync(driveRoot);

    public Task<UsbKeyRegistration> RegisterUsbKeyAsync(string driveRoot, string name)
        => TrayPipeClient.RegisterUsbKeyAsync(driveRoot, name);

    public Task DeleteUsbKeyAsync(string keyId) => TrayPipeClient.DeleteUsbKeyAsync(keyId);
}
