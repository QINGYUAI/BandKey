namespace BandKeyService;

public sealed record CommandLineOptions(
    string ConfigFile,
    string Urls,
    string? PairPin,
    bool DevMode,
    int LanTcpPort,
    int LanUdpPort,
    string? PipeSuffix = null,
    string? UsbTestRoot = null);

public static class CommandLine
{
    public static CommandLineOptions Parse(string[] args)
    {
        string? config = null;
        string urls = "http://0.0.0.0:23234";
        string? pairPin = null;
        string? pipeSuffix = null;
        string? usbTestRoot = null;
        var devMode = false;
        var lanTcpPort = LanListener.DefaultTcpPort;
        var lanUdpPort = LanListener.DefaultUdpPort;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when i + 1 < args.Length:
                    config = args[++i];
                    break;
                case "--urls" when i + 1 < args.Length:
                    urls = args[++i];
                    break;
                case "--pair-pin" when i + 1 < args.Length:
                    pairPin = args[++i];
                    break;
                case "--pipe-suffix" when i + 1 < args.Length:
                    pipeSuffix = args[++i];
                    break;
                case "--usb-test-root" when i + 1 < args.Length:
                    usbTestRoot = args[++i];
                    break;
                case "--lan-tcp-port" when i + 1 < args.Length:
                    lanTcpPort = ParsePort(args[++i], "--lan-tcp-port");
                    break;
                case "--lan-udp-port" when i + 1 < args.Length:
                    lanUdpPort = ParsePort(args[++i], "--lan-udp-port");
                    break;
                case "--dev":
                    devMode = true;
                    break;
            }
        }

        config ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "BandKey",
            "devices.json");

        // 伪卷源仅用于开发联调，生产模式忽略该参数。
        if (!devMode)
        {
            usbTestRoot = null;
        }

        return new CommandLineOptions(
            config,
            urls,
            pairPin,
            devMode,
            lanTcpPort,
            lanUdpPort,
            pipeSuffix,
            usbTestRoot);
    }

    private static int ParsePort(string value, string option)
    {
        return int.TryParse(value, out var port) && port is > 0 and <= 65535
            ? port
            : throw new ArgumentException($"{option} 端口无效：{value}");
    }
}
