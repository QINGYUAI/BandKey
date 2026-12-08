using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using BandKeyBle;

namespace BandKeyTray;

internal static class Program
{
    private static readonly ServiceApi Api = new();
    private static readonly ToolStripMenuItem ServiceItem = new("服务：检查中…");
    private static readonly ToolStripMenuItem PairingItem = new("配对新设备…");
    private static readonly List<ToolStripMenuItem> ThemeItems = new();

    private static NotifyIcon? _tray;
    private static Icon? _trayIcon;
    private static BleUnlockServer? _ble;
    private static TrayPopoverForm? _popover;
    private static System.Windows.Forms.Timer? _startupTimer;
    private static System.Windows.Forms.Timer? _updateTimer;
    private static string? _lastNotifiedPin;
    private static bool _polling;
    private static bool _exiting;
    private static bool _updateNotificationPending;

    [STAThread]
    private static void Main(string[] args)
    {
        TechAppearance.Load();
        ApplicationConfiguration.Initialize();
#if DEBUG
        if (TryShowPreview(args))
        {
            return;
        }
#endif
        TrayLog.Write($"tray start, version={typeof(Program).Assembly.GetName().Version}");

        _ble = new BleUnlockServer(TrayLog.Write, TrayPipeClient.RpcAsync);
        _ = _ble.StartAsync();

        _trayIcon = TechIconFactory.CreateTrayIcon();
        _tray = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "BandKey · 电脑钥匙",
            Visible = true
        };

        _tray.ContextMenuStrip = BuildContextMenu();
        _tray.DoubleClick += (_, _) => ShowControlCenter();
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (!_updateNotificationPending)
            {
                return;
            }

            _updateNotificationPending = false;
            ShowUpdateDialog();
        };

        var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += (_, _) => _ = PollAsync();
        timer.Start();

        _updateTimer = new System.Windows.Forms.Timer { Interval = 7000 };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer?.Stop();
            _updateTimer?.Dispose();
            _updateTimer = null;
            await AutoCheckUpdatesAsync();
        };
        _updateTimer.Start();

        if (args.Any(argument =>
                string.Equals(argument, "--control-center", StringComparison.OrdinalIgnoreCase)))
        {
            _startupTimer = new System.Windows.Forms.Timer { Interval = 450 };
            _startupTimer.Tick += (_, _) =>
            {
                _startupTimer?.Stop();
                _startupTimer?.Dispose();
                _startupTimer = null;
                ShowControlCenter();
            };
            _startupTimer.Start();
        }

        Application.Run();
    }

#if DEBUG
    private static bool TryShowPreview(string[] args)
    {
        var now = DateTimeOffset.UtcNow;
        if (args.Any(argument =>
                string.Equals(argument, "--preview-update", StringComparison.OrdinalIgnoreCase)))
        {
            Application.Run(new UpdateDialog());
            return true;
        }

        if (args.Any(argument =>
                string.Equals(argument, "--preview-pairing", StringComparison.OrdinalIgnoreCase)))
        {
            Application.Run(new PairingDialog(new PairingInfo(
                "我的手机",
                "284196",
                now,
                now.AddMinutes(5),
                "A1B2-C3D4-E5F6-7890")));
            return true;
        }

        if (args.Any(argument =>
                string.Equals(argument, "--preview-credential", StringComparison.OrdinalIgnoreCase)))
        {
            Application.Run(new CredentialDialog());
            return true;
        }

        if (args.Any(argument =>
                string.Equals(argument, "--preview-devices", StringComparison.OrdinalIgnoreCase)))
        {
            var devices = new List<DeviceInfo>
            {
                new("bk_7f3a91c2e84b9c21", "我的手机", now.AddDays(-1)),
                new("bk_2d8144c8b27a4a70", "备用 iPhone", now.AddDays(-12)),
                new("bk_9b04c31db6e18c", "办公室手环", now.AddDays(-55))
            };
            Application.Run(new DevicesDialog(new ServiceApi(), devices));
            return true;
        }

        return false;
    }
#endif

    private static ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new TechMenuRenderer(),
            BackColor = TechPalette.Surface,
            ForeColor = TechPalette.Text,
            Font = TechPalette.Body,
            ShowImageMargin = false,
            Padding = new Padding(0, 6, 0, 6)
        };
        menu.Items.Add("控制中心", null, (_, _) => ShowControlCenter());

        var appearance = new ToolStripMenuItem("主题");
        ThemeItems.Clear();
        foreach (var theme in Enum.GetValues<TechTheme>())
        {
            var item = new ToolStripMenuItem(TechAppearance.Label(theme))
            {
                Checked = theme == TechAppearance.Current,
                CheckOnClick = false,
                Tag = theme,
                ForeColor = theme == TechAppearance.Current ? TechPalette.Mint : TechPalette.Text,
                Padding = new Padding(8, 5, 8, 5)
            };
            item.Click += (_, _) => SelectTheme(theme);
            ThemeItems.Add(item);
            appearance.DropDownItems.Add(item);
        }
        appearance.DropDown.Renderer = new TechMenuRenderer();
        appearance.DropDown.BackColor = TechPalette.Surface;
        appearance.DropDown.ForeColor = TechPalette.Text;
        appearance.DropDown.Padding = new Padding(0, 6, 0, 6);
        menu.Items.Add(appearance);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(ServiceItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置解锁凭据", null, (_, _) => ShowCredentialDialog());
        menu.Items.Add(PairingItem);
        menu.Items.Add("已授权设备…", null, (_, _) => ShowDevices());
        menu.Items.Add("U 盘钥匙…", null, (_, _) => ShowUsbKeys());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("蓝牙状态", null, (_, _) => ShowBleStatus());
        menu.Items.Add("重启蓝牙广播", null, (_, _) => RestartBle());
        menu.Items.Add("打开日志目录", null, (_, _) => OpenLogDirectory());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("检查更新…", null, (_, _) => ShowUpdateDialog());
        menu.Items.Add("使用文档", null, (_, _) => OpenDocumentation());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApplication());

        PairingItem.Click += (_, _) => ShowPairingPin();
        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripMenuItem)
            {
                item.Padding = new Padding(8, 5, 8, 5);
            }
        }
        return menu;
    }

    private static void SelectTheme(TechTheme theme)
    {
        if (TechAppearance.Current == theme)
        {
            return;
        }

        TechAppearance.Select(theme);
        var nextIcon = TechIconFactory.CreateTrayIcon();
        var previousIcon = _trayIcon;
        _trayIcon = nextIcon;
        if (_tray is not null)
        {
            _tray.Icon = nextIcon;
        }
        previousIcon?.Dispose();

        foreach (var item in ThemeItems)
        {
            item.Checked = item.Tag is TechTheme value && value == theme;
        }

        if (_tray?.ContextMenuStrip is { } menu)
        {
            menu.BackColor = TechPalette.Surface;
            menu.ForeColor = TechPalette.Text;
            UpdateMenuColors(menu.Items);
            foreach (var item in ThemeItems)
            {
                item.ForeColor = item.Checked ? TechPalette.Mint : TechPalette.Text;
            }
            menu.Invalidate(true);
        }

        var reopenPopover = _popover is { IsDisposed: false, Visible: true };
        if (_popover is { IsDisposed: false })
        {
            _popover.Close();
        }
        if (reopenPopover)
        {
            var timer = new System.Windows.Forms.Timer { Interval = 120 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                if (!_exiting)
                {
                    ShowControlCenter();
                }
            };
            timer.Start();
        }
    }

    private static void UpdateMenuColors(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            if (item != ServiceItem)
            {
                item.ForeColor = TechPalette.Text;
            }
            if (item is ToolStripMenuItem menuItem && menuItem.DropDownItems.Count > 0)
            {
                UpdateMenuColors(menuItem.DropDownItems);
            }
        }
    }

    private static void ShowControlCenter()
    {
        if (_popover is { IsDisposed: false })
        {
            if (!_popover.Visible)
            {
                _popover.ShowNearTray();
            }
            else
            {
                _popover.Activate();
            }

            return;
        }

        _popover = new TrayPopoverForm(
            Api,
            () => new BleUiState(
                _ble?.Status ?? "未初始化",
                _ble?.IsAdvertising ?? false,
                _ble?.ConnectedClientCount ?? 0),
            ShowPairingPin,
            ShowDevices,
            ShowUsbKeys,
            ShowCredentialDialog,
            RestartBle,
            OpenLogDirectory,
            ShowUpdateDialog,
            OpenDocumentation);
        _popover.FormClosed += (_, _) => _popover = null;
        _popover.ShowNearTray();
    }

    private static async void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        try
        {
            _startupTimer?.Stop();
            _startupTimer?.Dispose();
            _startupTimer = null;
            _updateTimer?.Stop();
            _updateTimer?.Dispose();
            _updateTimer = null;
            _popover?.Close();
            _popover = null;

            if (_tray is not null)
            {
                _tray.Visible = false;
                _tray.ContextMenuStrip = null;
                _tray.Dispose();
                _tray = null;
            }

            if (_ble is not null)
            {
                try
                {
                    await _ble.DisposeAsync();
                }
                catch (Exception ex)
                {
                    TrayLog.Write("ble shutdown failed: " + ex);
                }
                finally
                {
                    _ble = null;
                }
            }
        }
        finally
        {
            _trayIcon?.Dispose();
            _trayIcon = null;
            Application.Exit();
        }
    }

    private static async Task PollAsync()
    {
        // 控制中心打开时由它自己刷新，避免托盘和窗口同时轮询服务。
        if (_polling || _popover is { IsDisposed: false, Visible: true })
        {
            return;
        }

        _polling = true;
        try
        {
            var snapshot = await Api.GetSnapshotAsync();
            if (snapshot is null)
            {
                MarkServiceOffline();
                return;
            }

            ServiceItem.Text = "服务：运行中";
            ServiceItem.ForeColor = TechPalette.Success;

            var pairing = snapshot.Pairing;
            if (pairing is null)
            {
                _lastNotifiedPin = null;
                PairingItem.Text = "配对新设备…";
                return;
            }

            PairingItem.Text = $"配对 PIN：{FormatPin(pairing.Pin)}";
            if (pairing.Pin == _lastNotifiedPin)
            {
                return;
            }

            _lastNotifiedPin = pairing.Pin;
            TrayLog.Write($"pairing request from '{pairing.DeviceName}'");
            _tray?.ShowBalloonTip(
                10_000,
                "收到配对请求",
                $"设备：{pairing.DeviceName}\nPIN：{FormatPin(pairing.Pin)}\n请在手机上输入该 PIN。",
                ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            MarkServiceOffline();
            TrayLog.Write("poll failed: " + ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private static async Task AutoCheckUpdatesAsync()
    {
        if (!UpdateChecker.IsAutoCheckDue())
        {
            return;
        }

        try
        {
            var result = await UpdateChecker.CheckAsync();
            UpdateChecker.MarkAutoCheckCompleted();
            if (!result.IsNewer)
            {
                return;
            }

            _updateNotificationPending = true;
            _tray?.ShowBalloonTip(
                10_000,
                "发现 BandKey 新版本",
                $"v{result.Release.VersionName} 已发布\n点击查看版本说明并更新",
                ToolTipIcon.Info);
            TrayLog.Write($"update available: {result.Release.VersionName}");
        }
        catch (Exception ex)
        {
            TrayLog.Write("auto update check failed: " + ex.Message);
        }
    }

    private static void ShowUpdateDialog()
    {
        _updateNotificationPending = false;
        using var dialog = new UpdateDialog();
        if (_popover is { IsDisposed: false, Visible: true })
        {
            dialog.ShowDialog(_popover);
        }
        else
        {
            dialog.ShowDialog();
        }
    }

    private static void OpenDocumentation()
    {
        if (!UpdateChecker.OpenExternal(UpdateChecker.DocsUrl))
        {
            TechMessageBox.Show(
                null,
                "无法打开默认浏览器，请手动访问：\n" + UpdateChecker.DocsUrl,
                "打开文档失败",
                TechMessageKind.Warning);
        }
    }

    private static void MarkServiceOffline()
    {
        ServiceItem.Text = "服务：未运行";
        ServiceItem.ForeColor = TechPalette.Danger;
        PairingItem.Text = "配对新设备…";
        _lastNotifiedPin = null;
    }

    private static async void ShowCredentialDialog()
    {
        using var dialog = new CredentialDialog();
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(dialog.Account))
        {
            TechMessageBox.Show(null, "请输入 Windows 账户。", "解锁凭据", TechMessageKind.Warning);
            return;
        }

        if (string.IsNullOrEmpty(dialog.Password))
        {
            TechMessageBox.Show(
                null,
                "请输入 Windows 登录密码（不是 PIN）。",
                "解锁凭据",
                TechMessageKind.Warning);
            return;
        }

        if (!string.Equals(dialog.Password, dialog.ConfirmPassword, StringComparison.Ordinal))
        {
            TechMessageBox.Show(null, "两次输入的密码不一致。", "解锁凭据", TechMessageKind.Warning);
            return;
        }

        var slash = dialog.Account.IndexOf('\\');
        var domain = slash > 0 ? dialog.Account[..slash] : "";
        var username = slash > 0 ? dialog.Account[(slash + 1)..] : dialog.Account;

        try
        {
            var result = await TrayPipeClient.SaveCredentialAsync(domain, username, dialog.Password);
            if (result.PipeUnavailable)
            {
                TechMessageBox.Show(
                    null,
                    "无法连接电脑钥匙服务：" + result.Error + "\n\n请确认“服务状态”为运行中。",
                    "解锁凭据",
                    TechMessageKind.Danger);
                return;
            }

            if (!result.Success)
            {
                var message = result.Error switch
                {
                    "UserMismatch" => "服务拒绝了其他 Windows 用户的凭据，请使用当前登录账户。",
                    "InvalidPassword" => "Windows 密码验证失败。\n\n请输入登录 Windows 时使用的密码，而不是 PIN。",
                    "InvalidRequest" => "提交的账户信息无效。",
                    "WriteFailed" => "凭据写入失败，请检查 C:\\ProgramData\\BandKey 权限。",
                    _ => "保存失败：" + result.Error
                };
                TechMessageBox.Show(null, message, "解锁凭据", TechMessageKind.Danger);
                return;
            }

            TechMessageBox.Show(null, "凭据已保存。", "解锁凭据", TechMessageKind.Success);
        }
        catch (Exception ex)
        {
            TechMessageBox.Show(
                null,
                "保存失败：" + ex.Message + "\n\n请确认“服务状态”为运行中。",
                "解锁凭据",
                TechMessageKind.Danger);
        }
    }

    private static async void ShowPairingPin()
    {
        try
        {
            var pairing = await Api.GetPairingAsync();
            if (pairing is null)
            {
                var mode = await Api.OpenPairingAsync();
                if (!mode.Success)
                {
                    var message = mode.Error switch
                    {
                        "pairing_locked" => "配对尝试次数过多，已暂时锁定。请稍后再试。",
                        _ => "无法开启配对模式：" + mode.Error
                    };
                    TechMessageBox.Show(null, message, "配对请求", TechMessageKind.Warning);
                    return;
                }

                var expiresAt = mode.ExpiresAt?.ToLocalTime().ToString("HH:mm") ?? "5 分钟后";
                TechMessageBox.Show(
                    null,
                    $"配对模式已开启，有效期至 {expiresAt}。\n\n" +
                    "现在请在手机上点击“配对”，电脑收到请求后会自动显示 6 位 PIN。",
                    "配对新设备",
                    TechMessageKind.Success);
                return;
            }

            using var dialog = new PairingDialog(pairing);
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            TechMessageBox.Show(
                null,
                "无法连接电脑钥匙服务：" + ex.Message + "\n\n请确认“服务状态”为运行中。",
                "配对请求",
                TechMessageKind.Danger);
        }
    }

    private static async void ShowDevices()
    {
        try
        {
            var devices = await Api.GetDevicesAsync();
            using var dialog = new DevicesDialog(Api, devices);
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            TechMessageBox.Show(
                null,
                "无法读取已配对设备：" + ex.Message + "\n\n请确认“服务状态”为运行中。",
                "已配对设备",
                TechMessageKind.Danger);
        }
    }

    private static async void ShowUsbKeys()
    {
        try
        {
            var keys = await Api.GetUsbKeysAsync();
            using var dialog = new UsbKeysDialog(Api, keys);
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            TechMessageBox.Show(
                null,
                "无法读取 U 盘钥匙：" + ex.Message + "\n\n请确认“服务状态”为运行中。",
                "U 盘钥匙",
                TechMessageKind.Danger);
        }
    }

    private static void ShowBleStatus()
    {
        var status = _ble?.Status ?? "未初始化";
        TechMessageBox.Show(
            null,
            $"蓝牙状态：{status}\n\n手机请打开 BandKey，选择“蓝牙”模式后点击配对。",
            "蓝牙状态",
            TechMessageKind.Info);
    }

    private static async void RestartBle()
    {
        TrayLog.Write("restart BLE requested");
        if (_ble is not null)
        {
            await _ble.DisposeAsync();
        }

        _ble = new BleUnlockServer(TrayLog.Write, TrayPipeClient.RpcAsync);
        var ok = await _ble.StartAsync();
        TechMessageBox.Show(
            null,
            ok ? "蓝牙广播已重新启动。" : $"蓝牙启动失败：{_ble.Status}",
            "蓝牙状态",
            ok ? TechMessageKind.Success : TechMessageKind.Danger);
    }

    private static void OpenLogDirectory()
    {
        TrayLog.Write("open log directory");
        var directory = Path.GetDirectoryName(TrayLog.LogFile);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
    }

    private static string FormatPin(string pin)
    {
        return pin.Length == 6 ? pin[..3] + " " + pin[3..] : pin;
    }
}
