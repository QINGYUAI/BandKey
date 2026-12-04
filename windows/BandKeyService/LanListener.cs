using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace BandKeyService;

/// <summary>
/// 局域网备用通道：
/// - UDP 47322 响应 BANDKEY_DISCOVER / LAN_DISCOVER 发现请求；
/// - TCP 47321 使用与 WebSocket/BLE 相同的 NDJSON JSON 协议。
/// 解锁仍然依赖手机私钥签名，发现报文本身不授予任何权限。
/// </summary>
public sealed class LanListener : IAsyncDisposable
{
    public const int DefaultTcpPort = 47321;
    public const int DefaultUdpPort = 47322;

    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private readonly RouterContext _router;
    private readonly int _tcpPort;
    private readonly int _udpPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _connectionSlots = new(
        NetworkGuard.MaxLanConnections,
        NetworkGuard.MaxLanConnections);
    private readonly PerSourceConnectionLimiter _sourceSlots = new(
        NetworkGuard.MaxConnectionsPerSource);
    private TcpListener? _tcp;
    private UdpClient? _udp;
    private Task? _tcpLoop;
    private Task? _udpLoop;

    public LanListener(
        RouterContext router,
        int tcpPort = DefaultTcpPort,
        int udpPort = DefaultUdpPort)
    {
        _router = router;
        _tcpPort = tcpPort;
        _udpPort = udpPort;
    }

    public bool TcpListening { get; private set; }
    public bool UdpListening { get; private set; }
    public int TcpPort => _tcpPort;
    public int UdpPort => _udpPort;

    public void Start()
    {
        try
        {
            _tcp = new TcpListener(IPAddress.Any, _tcpPort);
            _tcp.Start();
            TcpListening = true;
            _tcpLoop = Task.Run(() => RunTcpAsync(_cts.Token));
            ServiceLog.Write($"[lan] TCP listening on {_tcpPort}");
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[lan] TCP unavailable: {ex.Message}");
        }

        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, _udpPort));
            UdpListening = true;
            _udpLoop = Task.Run(() => RunUdpAsync(_cts.Token));
            ServiceLog.Write($"[lan] UDP discovery listening on {_udpPort}");
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[lan] UDP unavailable: {ex.Message}");
        }
    }

    private async Task RunTcpAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _tcp is not null)
        {
            TcpClient? client = null;
            var slotHeld = false;
            var sourceHeld = false;
            string? sourceKey = null;
            try
            {
                await _connectionSlots.WaitAsync(ct).ConfigureAwait(false);
                slotHeld = true;
                client = await _tcp.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                var connected = client;
                client = null;
                sourceKey = NetworkAddressUtil.NormalizeSourceKey(
                    (connected.Client.RemoteEndPoint as IPEndPoint)?.Address);
                if (!_sourceSlots.TryAcquire(sourceKey))
                {
                    ServiceLog.Write($"[lan] too many connections from {sourceKey}");
                    connected.Dispose();
                    continue;
                }

                sourceHeld = true;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleTcpClientAsync(connected, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _sourceSlots.Release(sourceKey!);
                        _connectionSlots.Release();
                    }
                }, CancellationToken.None);
                slotHeld = false;
                sourceHeld = false;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[lan] TCP accept error: {ex.Message}");
                try
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                client?.Dispose();
                if (sourceHeld && sourceKey is not null)
                {
                    _sourceSlots.Release(sourceKey);
                }
                if (slotHeld)
                {
                    _connectionSlots.Release();
                }
            }
        }
    }

    private async Task HandleTcpClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                if (client.Client.RemoteEndPoint is not IPEndPoint remote
                    || !NetworkAddressUtil.IsPrivateOrLoopback(remote.Address))
                {
                    return;
                }

                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Utf8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(stream, Utf8, 4096, leaveOpen: true) { AutoFlush = true };
                var lineReader = new BoundedLineReader(reader, NetworkGuard.MaxProtocolChars);
                var sourceKey = remote.Address.ToString();

                while (!ct.IsCancellationRequested)
                {
                    string? line;
                    try
                    {
                        line = await NetworkGuard.ReadLineWithIdleTimeoutAsync(lineReader, ct)
                            .ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        break;
                    }

                    if (line is null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    var reply = MessageRouter.Handle(line, _router, sourceKey);
                    try
                    {
                        await writer.WriteLineAsync(reply)
                            .WaitAsync(NetworkGuard.ResponseWriteTimeout, ct)
                            .ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        ServiceLog.Write($"[lan] response write timed out: {sourceKey}");
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[lan] TCP client error: {ex.Message}");
        }
    }

    private async Task RunUdpAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _udp is not null)
        {
            try
            {
                var result = await _udp.ReceiveAsync(ct).ConfigureAwait(false);
                var text = Utf8.GetString(result.Buffer).Trim();
                if (!text.StartsWith("BANDKEY_DISCOVER", StringComparison.OrdinalIgnoreCase)
                    && !text.StartsWith("LAN_DISCOVER", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!NetworkAddressUtil.IsPrivateOrLoopback(result.RemoteEndPoint.Address))
                {
                    continue;
                }

                var payload = JsonSerializer.Serialize(new
                {
                    @event = "BANDKEY_PC",
                    name = Environment.MachineName,
                    port = _tcpPort,
                    addresses = GetLocalIPv4Addresses()
                });
                var bytes = Utf8.GetBytes(payload);
                await _udp.SendAsync(bytes, result.RemoteEndPoint, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[lan] UDP error: {ex.Message}");
                try
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public static List<string> GetLocalIPv4Addresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up
                              && nic.NetworkInterfaceType is not NetworkInterfaceType.Loopback
                                  and not NetworkInterfaceType.Tunnel)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(address => address.Address.ToString())
                .Where(address => !address.StartsWith("169.254.", StringComparison.Ordinal))
                .Distinct()
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return new List<string>();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _tcp?.Stop();
        }
        catch
        {
            // 忽略关闭异常
        }

        try
        {
            _udp?.Dispose();
        }
        catch
        {
            // 忽略关闭异常
        }

        var tasks = new[] { _tcpLoop, _udpLoop }.Where(t => t is not null).Cast<Task>().ToArray();
        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
                // 停止超时不阻塞服务退出
            }
        }

        _cts.Dispose();
    }
}
