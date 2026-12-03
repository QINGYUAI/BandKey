using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BandKeyService;

[SupportedOSPlatform("windows")]
public static class DataDirectorySecurity
{
    public static void EnsureProtected(string directory, bool devMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!IsDedicatedDataDirectory(directory))
        {
            throw new InvalidOperationException(
                $"拒绝在共享目录上自动收紧 ACL：{directory}。请将 --config 放入名为 BandKey 的专用目录，" +
                "或使用 %TEMP%\\bandkey_* 目录进行开发测试。");
        }

        Directory.CreateDirectory(directory);

        using var identity = WindowsIdentity.GetCurrent();
        var currentSid = identity.User
                         ?? throw new UnauthorizedAccessException("无法确定当前服务账户");
        var administratorsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var allowedSids = new HashSet<SecurityIdentifier>
        {
            currentSid,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            administratorsSid
        };

        ProtectDirectory(directory, allowedSids);

        if (devMode)
        {
            ProtectKnownFiles(directory, allowedSids);
        }
        else
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var childDirectory in Directory.EnumerateDirectories(directory, "*", options))
            {
                ProtectDirectory(childDirectory, allowedSids);
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*", options))
            {
                ProtectFile(file, allowedSids);
            }
        }

        var outcomesDirectory = Path.Combine(directory, "outcomes");
        if (!Directory.Exists(outcomesDirectory))
        {
            return;
        }

        var outcomesOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        ProtectDirectory(outcomesDirectory, allowedSids);
        foreach (var childDirectory in Directory.EnumerateDirectories(outcomesDirectory, "*", outcomesOptions))
        {
            ProtectDirectory(childDirectory, allowedSids);
        }

        foreach (var file in Directory.EnumerateFiles(outcomesDirectory, "*", outcomesOptions))
        {
            ProtectFile(file, allowedSids);
        }
    }

    public static bool IsDedicatedDataDirectory(string directory)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var leafName = Path.GetFileName(fullPath);
        if (string.Equals(leafName, "BandKey", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var tempPrefix = tempRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase)
               && leafName.StartsWith("bandkey_", StringComparison.OrdinalIgnoreCase);
    }

    private static void ProtectKnownFiles(string directory, HashSet<SecurityIdentifier> allowedSids)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (IsBandKeyDataFile(Path.GetFileName(file)))
            {
                ProtectFile(file, allowedSids);
            }
        }
    }

    private static bool IsBandKeyDataFile(string fileName)
    {
        return string.Equals(fileName, "devices.json", StringComparison.OrdinalIgnoreCase)
               || string.Equals(fileName, "devices.json.bak", StringComparison.OrdinalIgnoreCase)
               || string.Equals(fileName, "username.txt", StringComparison.OrdinalIgnoreCase)
               || string.Equals(fileName, "credential.dat", StringComparison.OrdinalIgnoreCase)
               || string.Equals(fileName, "service.log", StringComparison.OrdinalIgnoreCase)
               || string.Equals(fileName, "service.log.1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(fileName, "last_pairing_pin.txt", StringComparison.OrdinalIgnoreCase)
               || (fileName.StartsWith("devices.json.", StringComparison.OrdinalIgnoreCase)
                   && fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
               || (fileName.StartsWith("credential.dat.", StringComparison.OrdinalIgnoreCase)
                   && fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
               || (fileName.StartsWith("username.txt.", StringComparison.OrdinalIgnoreCase)
                   && fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    private static void ProtectDirectory(
        string path,
        HashSet<SecurityIdentifier> allowedSids)
    {
        var directory = new DirectoryInfo(path);
        var security = directory.GetAccessControl(AccessControlSections.Access);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        RemoveAllRules(security);
        foreach (var sid in allowedSids)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        directory.SetAccessControl(security);
        VerifyRules(directory.GetAccessControl(AccessControlSections.Access), allowedSids);
    }

    private static void ProtectFile(string path, HashSet<SecurityIdentifier> allowedSids)
    {
        var file = new FileInfo(path);
        var security = file.GetAccessControl(AccessControlSections.Access);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        RemoveAllRules(security);
        foreach (var sid in allowedSids)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        file.SetAccessControl(security);
        VerifyRules(file.GetAccessControl(AccessControlSections.Access), allowedSids);
    }

    private static void RemoveAllRules(DirectorySecurity security)
    {
        var rules = security
            .GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToArray();
        foreach (var rule in rules)
        {
            security.RemoveAccessRuleSpecific(rule);
        }
    }

    private static void RemoveAllRules(FileSecurity security)
    {
        var rules = security
            .GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToArray();
        foreach (var rule in rules)
        {
            security.RemoveAccessRuleSpecific(rule);
        }
    }

    private static void VerifyRules(FileSystemSecurity security, HashSet<SecurityIdentifier> allowedSids)
    {
        var rules = security
            .GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>();
        foreach (var rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow
                || rule.IdentityReference is not SecurityIdentifier sid
                || !allowedSids.Contains(sid))
            {
                throw new UnauthorizedAccessException("数据目录包含未授权的访问控制项");
            }
        }
    }
}
