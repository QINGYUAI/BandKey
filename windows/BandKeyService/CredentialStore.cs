using System.Security.Cryptography;
using System.Text;

namespace BandKeyService;

public enum CredentialSaveResult
{
    Saved,
    InvalidRequest,
    UserMismatch,
    InvalidPassword,
    WriteFailed
}

public sealed class CredentialStore
{
    private const int MaxCredentialFileBytes = 64 * 1024;

    private readonly string _directory;
    private readonly string _bundlePath;
    private readonly string _usernamePath;
    private readonly string _credentialPath;
    private readonly object _gate = new();
    private bool _bundleCacheValid;
    private DateTime _bundleLastWriteUtc;
    private long _bundleLength;
    private string? _bundleUsername;

    public CredentialStore(string directory)
    {
        _directory = directory;
        _bundlePath = Path.Combine(directory, "credential.bundle");
        _usernamePath = Path.Combine(directory, "username.txt");
        _credentialPath = Path.Combine(directory, "credential.dat");
    }

    public string BundlePath => _bundlePath;

    public string UsernamePath => _usernamePath;

    public string CredentialPath => _credentialPath;

    public bool IsUsable
    {
        get
        {
            try
            {
                lock (_gate)
                {
                    if (File.Exists(_bundlePath))
                    {
                        return TryReadBundle(out _);
                    }

                    return HasUsableLegacyFiles();
                }
            }
            catch
            {
                return false;
            }
        }
    }

    public string? ReadUsername()
    {
        try
        {
            lock (_gate)
            {
                if (File.Exists(_bundlePath))
                {
                    return TryReadBundle(out var username) ? username : null;
                }

                return File.Exists(_usernamePath)
                    ? File.ReadAllText(_usernamePath).Trim()
                    : null;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 保存前由服务端完成身份和 LogonUser 校验；这里只负责原子落盘。
    /// credential.bundle 是包含用户名和密码的单一密文，旧文件仅作为兼容镜像。
    /// </summary>
    public CredentialSaveResult SaveVerified(string domain, string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || password is null)
        {
            return CredentialSaveResult.InvalidRequest;
        }

        if (password.Length == 0 || password.Contains('\0'))
        {
            return CredentialSaveResult.InvalidPassword;
        }

        var user = username.Trim();
        var dom = (domain ?? "").Trim().TrimEnd('\\');
        if (user.Length > 256 || dom.Length > 256 || password.Length > 1024
            || user.Contains('\n') || user.Contains('\r')
            || dom.Contains('\n') || dom.Contains('\r')
            || user.Contains('\0') || dom.Contains('\0'))
        {
            return CredentialSaveResult.InvalidRequest;
        }

        var fullUsername = string.IsNullOrEmpty(dom) ? user : $"{dom}\\{user}";
        byte[]? passwordBytes = null;
        byte[]? bundlePlaintext = null;
        byte[]? bundleProtected = null;
        byte[]? passwordProtected = null;
        try
        {
            passwordBytes = Encoding.Unicode.GetBytes(password);
            bundlePlaintext = CredentialBundle.Serialize(fullUsername, password);
            bundleProtected = Dpapi.Protect(bundlePlaintext);
            passwordProtected = Dpapi.Protect(passwordBytes);
            var usernameBytes = new UTF8Encoding(false).GetBytes(fullUsername);

            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                WriteBytesAtomically(_bundlePath, bundleProtected);
                _bundleCacheValid = false;
                _bundleUsername = null;
                TryWriteLegacyMirror(usernameBytes, passwordProtected);
            }

            return CredentialSaveResult.Saved;
        }
        catch
        {
            return CredentialSaveResult.WriteFailed;
        }
        finally
        {
            if (passwordBytes is not null)
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
            }

            if (bundlePlaintext is not null)
            {
                CryptographicOperations.ZeroMemory(bundlePlaintext);
            }
        }
    }

    private bool HasUsableLegacyFiles()
    {
        return File.Exists(_usernamePath)
               && new FileInfo(_usernamePath).Length > 0
               && File.Exists(_credentialPath)
               && new FileInfo(_credentialPath).Length > 0;
    }

    private bool TryReadBundle(out string? username)
    {
        username = null;
        try
        {
            var file = new FileInfo(_bundlePath);
            if (!file.Exists)
            {
                _bundleCacheValid = false;
                _bundleUsername = null;
                return false;
            }

            if (_bundleCacheValid
                && _bundleLastWriteUtc == file.LastWriteTimeUtc
                && _bundleLength == file.Length)
            {
                username = _bundleUsername;
                return username is not null;
            }

            _bundleCacheValid = false;
            _bundleUsername = null;
            if (file.Length is <= 0 or > MaxCredentialFileBytes)
            {
                SetBundleCache(file, null);
                return false;
            }

            var protectedBytes = File.ReadAllBytes(_bundlePath);
            if (protectedBytes.Length > MaxCredentialFileBytes)
            {
                return false;
            }

            var payload = Dpapi.Unprotect(protectedBytes);
            try
            {
                if (!CredentialBundle.TryReadUsername(payload, out var candidateUsername))
                {
                    SetBundleCache(file, null);
                    return false;
                }

                username = candidateUsername;
                SetBundleCache(file, candidateUsername);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(payload);
            }
        }
        catch
        {
            return false;
        }
    }

    private void SetBundleCache(FileInfo file, string? username)
    {
        _bundleLastWriteUtc = file.LastWriteTimeUtc;
        _bundleLength = file.Length;
        _bundleUsername = username;
        _bundleCacheValid = true;
    }

    private void TryWriteLegacyMirror(byte[] usernameBytes, byte[] passwordProtected)
    {
        string? usernameTemp = null;
        string? credentialTemp = null;
        byte[]? previousUsername = null;
        try
        {
            previousUsername = File.Exists(_usernamePath)
                && new FileInfo(_usernamePath).Length is > 0 and <= 4096
                ? File.ReadAllBytes(_usernamePath)
                : null;
            usernameTemp = WriteTempFile(_usernamePath, usernameBytes);
            credentialTemp = WriteTempFile(_credentialPath, passwordProtected);

            File.Move(usernameTemp, _usernamePath, overwrite: true);
            usernameTemp = null;
            try
            {
                File.Move(credentialTemp, _credentialPath, overwrite: true);
                credentialTemp = null;
            }
            catch
            {
                RestoreLegacyUsername(previousUsername);
                throw;
            }
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[credential] legacy mirror update failed: {ex.Message}");
        }
        finally
        {
            DeleteTempFile(usernameTemp);
            DeleteTempFile(credentialTemp);
        }
    }

    private void RestoreLegacyUsername(byte[]? previousUsername)
    {
        try
        {
            if (previousUsername is null)
            {
                File.Delete(_usernamePath);
            }
            else
            {
                WriteBytesAtomically(_usernamePath, previousUsername);
            }
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[credential] legacy username rollback failed: {ex.Message}");
        }
    }

    private static void WriteBytesAtomically(string path, byte[] contents)
    {
        string? temp = WriteTempFile(path, contents);
        try
        {
            File.Move(temp, path, overwrite: true);
            temp = null;
        }
        finally
        {
            DeleteTempFile(temp);
        }
    }

    private static string WriteTempFile(string path, byte[] contents)
    {
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                       FileOptions.WriteThrough))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            return temp;
        }
        catch
        {
            DeleteTempFile(temp);
            throw;
        }
    }

    private static void DeleteTempFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            // 临时文件清理失败不影响主流程
        }
    }
}
