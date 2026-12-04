using System.Reflection;

namespace BandKeyTray;

internal static class SignerPolicy
{
    private const string MetadataKey = "BandKeySignerSha256";

    public static string ExpectedSignerSha256 { get; } =
        typeof(SignerPolicy).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute =>
                string.Equals(attribute.Key, MetadataKey, StringComparison.Ordinal))
            ?.Value
            ?.Trim() ?? string.Empty;
}
