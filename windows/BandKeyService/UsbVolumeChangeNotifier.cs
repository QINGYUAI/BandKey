using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Channels;

namespace BandKeyService;

/// <summary>
/// 可移动卷到达/移除的信号源。UsbKeyWatcher 只在收到信号时枚举卷，
/// 空闲时不访问任何可移动设备。
/// </summary>
public interface IUsbVolumeChangeNotifier : IDisposable
{
    /// <summary>等待下一次卷到达或移除通知；取消时抛出 <see cref="OperationCanceledException"/>。</summary>
    Task WaitForChangeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 通过配置管理器订阅 <c>GUID_DEVINTERFACE_VOLUME</c> 的设备接口通知。
/// 服务运行在 Session 0，不需要窗口或消息循环；回调在系统线程池线程执行。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsUsbVolumeChangeNotifier : IUsbVolumeChangeNotifier
{
    private const uint FilterTypeDeviceInterface = 0;
    private const uint ActionArrival = 0;
    private const uint ActionRemoval = 1;

    // GUID_DEVINTERFACE_VOLUME {53F5630D-B6BF-11D0-94F2-00A0C91EFB8B}
    private static readonly Guid VolumeInterfaceClass = new("53f5630d-b6bf-11d0-94f2-00a0c91efb8b");

    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite
    });
    private readonly CMNotifyCallback _callback;
    private IntPtr _registration;
    private int _disposed;

    public WindowsUsbVolumeChangeNotifier()
    {
        // 委托必须保存在实例字段，注册期间不能被 GC 回收。
        _callback = OnNotify;
        var filter = new CMNotifyFilter
        {
            cbSize = (uint)Marshal.SizeOf<CMNotifyFilter>(),
            FilterType = FilterTypeDeviceInterface,
            Data = new CMNotifyFilterUnion { ClassGuid = VolumeInterfaceClass }
        };
        var result = CM_Register_Notification(ref filter, IntPtr.Zero, _callback, out _registration);
        if (result != 0)
        {
            _registration = IntPtr.Zero;
            _changes.Writer.TryComplete();
            throw new InvalidOperationException($"CM_Register_Notification failed: {result}");
        }
    }

    public Task WaitForChangeAsync(CancellationToken cancellationToken)
        => _changes.Reader.ReadAsync(cancellationToken).AsTask();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var registration = Interlocked.Exchange(ref _registration, IntPtr.Zero);
        if (registration != IntPtr.Zero)
        {
            _ = CM_Unregister_Notification(registration);
        }

        _changes.Writer.TryComplete();
    }

    private uint OnNotify(IntPtr hNotify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize)
    {
        if (action is ActionArrival or ActionRemoval && Volatile.Read(ref _disposed) == 0)
        {
            _changes.Writer.TryWrite(true);
        }

        return 0; // ERROR_SUCCESS
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CMNotifyFilter
    {
        public uint cbSize;
        public uint Flags;
        public uint FilterType;
        public uint Reserved;
        public CMNotifyFilterUnion Data;
    }

    // 原生联合体包含 WCHAR InstanceId[MAX_DEVICE_ID_LEN]（200 个字符 = 400 字节），
    // sizeof(CM_NOTIFY_FILTER) 为 416；cbSize 不符时 CM_Register_Notification 返回 CR_INVALID_DATA。
    [StructLayout(LayoutKind.Explicit, Size = 400)]
    private struct CMNotifyFilterUnion
    {
        [FieldOffset(0)]
        public Guid ClassGuid;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint CMNotifyCallback(
        IntPtr hNotify,
        IntPtr context,
        uint action,
        IntPtr eventData,
        uint eventDataSize);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Register_Notification(
        ref CMNotifyFilter filter,
        IntPtr context,
        CMNotifyCallback callback,
        out IntPtr notifyContext);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Unregister_Notification(IntPtr notifyContext);
}

/// <summary>卷通知注册失败时的回退：按固定间隔唤醒枚举，行为与旧版轮询一致。</summary>
public sealed class PollingUsbVolumeChangeNotifier : IUsbVolumeChangeNotifier
{
    private readonly TimeSpan _interval;

    public PollingUsbVolumeChangeNotifier(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }

        _interval = interval;
    }

    public async Task WaitForChangeAsync(CancellationToken cancellationToken)
        => await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);

    public void Dispose()
    {
    }
}

/// <summary>仅开发用合成卷源：不产生事件，由 USB_TEST_REPLUG 主动唤醒。</summary>
public sealed class SilentUsbVolumeChangeNotifier : IUsbVolumeChangeNotifier
{
    public async Task WaitForChangeAsync(CancellationToken cancellationToken)
        => await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);

    public void Dispose()
    {
    }
}
