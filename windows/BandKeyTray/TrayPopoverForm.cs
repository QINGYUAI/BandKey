using System.Drawing;
using System.Windows.Forms;

namespace BandKeyTray;

internal sealed record BleUiState(string Status, bool Advertising, int ConnectedClients);

internal sealed class TrayPopoverForm : TechForm
{
    private readonly ServiceApi _api;
    private readonly Func<BleUiState> _bleState;
    private readonly Action _showPairing;
    private readonly Action _showDevices;
    private readonly Action _showUsbKeys;
    private readonly Action _showCredential;
    private readonly Action _restartBle;
    private readonly Action _openLog;
    private readonly Action _showUpdates;
    private readonly Action _openDocs;
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 2000 };

    private readonly TechStatusPill _servicePill = new();
    private readonly ToolTip _versionTip = new();
    private readonly Label _version = new();
    private readonly Label _heroTitle = new();
    private readonly Label _heroDescription = new();
    private readonly TechReadyCard _readyCard = new();
    private readonly TechMetric _bleMetric = new();
    private readonly TechMetric _pairedMetric = new();
    private readonly TechMetric _credentialMetric = new();
    private readonly TechActionButton _pairingAction = new();
    private readonly TechActionButton _usbAction = new();
    private readonly TechActionButton _nfcAction = new();
    private readonly TechActionButton _devicesAction = new();
    private readonly TechActionButton _credentialAction = new();
    private readonly TechActionButton _refreshAction = new();

    private PairingInfo? _pairing;
    private bool _refreshing;

    public TrayPopoverForm(
        ServiceApi api,
        Func<BleUiState> bleState,
        Action showPairing,
        Action showDevices,
        Action showUsbKeys,
        Action showCredential,
        Action restartBle,
        Action openLog,
        Action showUpdates,
        Action openDocs)
        : base("控制中心", new Size(560, 740))
    {
        _api = api;
        _bleState = bleState;
        _showPairing = showPairing;
        _showDevices = showDevices;
        _showUsbKeys = showUsbKeys;
        _showCredential = showCredential;
        _restartBle = restartBle;
        _openLog = openLog;
        _showUpdates = showUpdates;
        _openDocs = openDocs;

        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Body.Padding = new Padding(28, 12, 28, 18);
        BuildContent();

        _pollTimer.Tick += (_, _) => _ = RefreshAsync();
        Shown += (_, _) =>
        {
            _pollTimer.Start();
            _ = RefreshAsync();
        };
        FormClosed += (_, _) =>
        {
            _pollTimer.Dispose();
            _versionTip.Dispose();
        };
    }

    public void ShowNearTray()
    {
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        var x = Cursor.Position.X - Width / 2;
        x = Math.Clamp(x, screen.Left + 12, screen.Right - Width - 12);
        var y = Math.Max(screen.Top + 12, screen.Bottom - Height - 12);
        Location = new Point(x, y);
        Show();
        Activate();
    }

    private void BuildContent()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 17,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

        var statusRow = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        _servicePill.Location = new Point(0, 1);
        _servicePill.SetStatus("正在检查服务", TechPalette.Muted);
        _version.Text = "v" + (typeof(TrayPopoverForm).Assembly.GetName().Version?.ToString(3) ?? "1.8.0");
        _version.AutoSize = true;
        _version.Font = TechPalette.MonoSmall;
        _version.ForeColor = TechPalette.Muted;
        _version.BackColor = Color.Transparent;
        _version.Cursor = Cursors.Hand;
        _version.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _version.Location = new Point(statusRow.Width - _version.Width, 6);
        _versionTip.SetToolTip(_version, "检查软件更新");
        _version.Click += (_, _) => _showUpdates();
        statusRow.Controls.Add(_servicePill);
        statusRow.Controls.Add(_version);
        statusRow.Resize += (_, _) => _version.Left = Math.Max(0, statusRow.Width - _version.Width);

        var hero = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hero.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        hero.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _heroTitle.Text = "正在检查本机状态";
        _heroTitle.AutoSize = false;
        _heroTitle.Dock = DockStyle.Fill;
        _heroTitle.Font = TechPalette.HeroTitle;
        _heroTitle.ForeColor = TechPalette.Text;
        _heroTitle.BackColor = Color.Transparent;
        _heroTitle.TextAlign = ContentAlignment.MiddleLeft;
        _heroTitle.Margin = new Padding(0);

        _heroDescription.Text = "正在读取服务、设备与凭据状态。";
        _heroDescription.AutoSize = false;
        _heroDescription.Dock = DockStyle.Fill;
        _heroDescription.Font = TechPalette.Body;
        _heroDescription.ForeColor = TechPalette.Muted;
        _heroDescription.BackColor = Color.Transparent;
        _heroDescription.TextAlign = ContentAlignment.TopLeft;
        _heroDescription.Margin = new Padding(0, 2, 0, 0);

        hero.Controls.Add(_heroTitle, 0, 0);
        hero.Controls.Add(_heroDescription, 0, 1);

        _readyCard.Dock = DockStyle.Fill;
        _readyCard.Margin = new Padding(0);

        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.334f));
        metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _bleMetric.Caption = "蓝牙广播";
        _bleMetric.Value = "检查中";
        _bleMetric.Dock = DockStyle.Fill;
        _bleMetric.Margin = new Padding(0);
        _pairedMetric.Caption = "手机 / U盘";
        _pairedMetric.Value = "—";
        _pairedMetric.Dock = DockStyle.Fill;
        _pairedMetric.Margin = new Padding(0);
        _credentialMetric.Caption = "解锁凭据";
        _credentialMetric.Value = "检查中";
        _credentialMetric.Dock = DockStyle.Fill;
        _credentialMetric.Margin = new Padding(0);
        metrics.Controls.Add(_bleMetric, 0, 0);
        metrics.Controls.Add(CreateTelemetryDivider(), 1, 0);
        metrics.Controls.Add(_pairedMetric, 2, 0);
        metrics.Controls.Add(CreateTelemetryDivider(), 3, 0);
        metrics.Controls.Add(_credentialMetric, 4, 0);

        var telemetry = new TechCard
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Radius = 15,
            Padding = new Padding(0)
        };
        telemetry.Controls.Add(metrics);

        ConfigureAction(_pairingAction, "配对新设备", TechActionGlyph.Key, true);
        _pairingAction.SubText = "开启 5 分钟配对模式";
        _pairingAction.Dock = DockStyle.Fill;
        _pairingAction.Margin = new Padding(0);

        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));

        ConfigureAction(_usbAction, "U 盘钥匙", TechActionGlyph.Drive, false);
        _usbAction.SubText = "插入 U 盘绑定";
        _usbAction.Dock = DockStyle.Fill;
        _usbAction.Margin = new Padding(4, 0, 0, 4);

        ConfigureAction(_devicesAction, "已配对设备", TechActionGlyph.Devices, false);
        _devicesAction.SubText = "设备管理";
        _devicesAction.Dock = DockStyle.Fill;
        _devicesAction.Margin = new Padding(0, 0, 4, 4);

        ConfigureAction(_credentialAction, "解锁凭据", TechActionGlyph.Lock, false);
        _credentialAction.SubText = "Windows 密码";
        _credentialAction.Dock = DockStyle.Fill;
        _credentialAction.Margin = new Padding(0, 4, 4, 4);

        ConfigureAction(_nfcAction, "NFC 钥匙", TechActionGlyph.Nfc, false);
        _nfcAction.SubText = "由手机管理";
        _nfcAction.Dock = DockStyle.Fill;
        _nfcAction.Margin = new Padding(4, 4, 0, 4);

        ConfigureAction(_refreshAction, "重新广播", TechActionGlyph.Refresh, false);
        _refreshAction.SubText = "蓝牙外设";
        _refreshAction.Dock = DockStyle.Fill;
        _refreshAction.Margin = new Padding(0, 4, 0, 0);

        actions.Controls.Add(_devicesAction, 0, 0);
        actions.Controls.Add(_usbAction, 1, 0);
        actions.Controls.Add(_credentialAction, 0, 1);
        actions.Controls.Add(_nfcAction, 1, 1);
        actions.Controls.Add(_refreshAction, 0, 2);
        actions.SetColumnSpan(_refreshAction, 2);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0, 11, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Paint += (_, e) =>
        {
            using var divider = new Pen(TechPalette.BorderSoft);
            e.Graphics.DrawLine(divider, 0, 0, footer.Width, 0);
        };

        var local = new Label
        {
            Text = "仅限本机局域网 · DPAPI 保护",
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = TechPalette.Micro,
            ForeColor = TechPalette.Muted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 12, 0)
        };

        var links = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0, 7, 0, 0)
        };
        links.Controls.Add(CreateLink("日志", _openLog));
        links.Controls.Add(CreateLink("更新", _showUpdates));
        links.Controls.Add(CreateLink("文档", _openDocs));

        footer.Controls.Add(local, 0, 0);
        footer.Controls.Add(links, 1, 0);

        root.Controls.Add(statusRow, 0, 0);
        root.Controls.Add(hero, 0, 2);
        root.Controls.Add(_readyCard, 0, 4);
        root.Controls.Add(CreateSectionHeader("实时状态"), 0, 6);
        root.Controls.Add(telemetry, 0, 8);
        root.Controls.Add(_pairingAction, 0, 10);
        root.Controls.Add(CreateSectionHeader("快捷管理"), 0, 12);
        root.Controls.Add(actions, 0, 14);
        root.Controls.Add(footer, 0, 16);

        _pairingAction.Click += (_, _) => _showPairing();
        _usbAction.Click += (_, _) => _showUsbKeys();
        _nfcAction.Click += (_, _) => ShowNfcInfo();
        _devicesAction.Click += (_, _) => _showDevices();
        _credentialAction.Click += (_, _) => _showCredential();
        _refreshAction.Click += (_, _) => _restartBle();

        Body.Controls.Add(root);
    }

    private static Label CreateLink(string text, Action action)
    {
        var link = new Label
        {
            Text = text,
            AutoSize = true,
            Font = TechPalette.Micro,
            ForeColor = TechPalette.Muted,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand,
            Margin = new Padding(14, 0, 0, 0)
        };
        link.MouseEnter += (_, _) => link.ForeColor = TechPalette.Mint;
        link.MouseLeave += (_, _) => link.ForeColor = TechPalette.Muted;
        link.Click += (_, _) => action();
        return link;
    }

    private static void ConfigureAction(
        TechActionButton button,
        string text,
        TechActionGlyph glyph,
        bool primary)
    {
        button.Text = text;
        button.Glyph = glyph;
        button.Primary = primary;
        button.Height = primary ? 68 : 56;
    }

    private static Panel CreateTelemetryDivider()
    {
        return new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = TechPalette.BorderSoft,
            Margin = new Padding(0, 14, 0, 14)
        };
    }

    private static Control CreateSectionHeader(string title)
    {
        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        header.Paint += (_, e) =>
        {
            var titleSize = TextRenderer.MeasureText(title, TechPalette.SectionTitle);
            TextRenderer.DrawText(
                e.Graphics,
                title,
                TechPalette.SectionTitle,
                new Rectangle(0, 0, titleSize.Width + 2, header.Height),
                TechPalette.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            var lineStart = titleSize.Width + 10;
            if (header.Width <= lineStart)
            {
                return;
            }

            using var line = new Pen(TechPalette.BorderSoft);
            e.Graphics.DrawLine(line, lineStart, header.Height / 2f, header.Width, header.Height / 2f);
        };
        return header;
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || IsDisposed)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var snapshot = await _api.GetSnapshotAsync();
            if (IsDisposed)
            {
                return;
            }

            if (snapshot is null)
            {
                _pairing = null;
                ApplyState(false, null, null);
                return;
            }

            _pairing = snapshot.Pairing;
            ApplyState(true, snapshot.Status, snapshot.Pairing);
        }
        catch (Exception ex)
        {
            TrayLog.Write("control center refresh failed: " + ex.Message);
            if (!IsDisposed)
            {
                ApplyState(false, null, null);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyState(bool online, ServiceStatus? status, PairingInfo? pairing)
    {
        var ble = _bleState();
        var paired = status?.PairedCount ?? 0;
        var usbCount = status?.UsbKeyCount ?? 0;
        var credentialSet = status?.CredentialSet == true;
        var rejected = status?.CredentialRejected == true;
        var ready = online && status?.Ready == true && !rejected;
        var nfcVerified = online && status?.NfcLastUsedAt is not null;
        var trustCount = (online ? 1 : 0)
                         + (paired > 0 || usbCount > 0 ? 1 : 0)
                         + (credentialSet && !rejected ? 1 : 0);

        string readyTitle;
        string readyDetail;
        Color readyTone;

        if (!online)
        {
            _servicePill.SetStatus("服务未运行", TechPalette.Danger);
            _heroTitle.Text = "电脑钥匙服务离线";
            _heroDescription.Text = "请启动 BandKeyService，或在服务管理器中重新启动。";
            readyTitle = "解锁安全链路未建立";
            readyDetail = "启动服务后将自动恢复";
            readyTone = TechPalette.Danger;
        }
        else if (rejected)
        {
            _servicePill.SetStatus("凭据已失效", TechPalette.Danger);
            _heroTitle.Text = "Windows 拒绝了凭据";
            _heroDescription.Text = "请重新保存 Windows 登录密码，再尝试自动解锁。";
            readyTitle = "Windows 凭据已失效";
            readyDetail = "已保存的密码被系统拒绝";
            readyTone = TechPalette.Danger;
        }
        else if (ready)
        {
            _servicePill.SetStatus("服务运行中", TechPalette.Success);
            _heroTitle.Text = "本机已就绪";
            _heroDescription.Text = paired > 0 && usbCount > 0
                ? "手机与 U 盘钥匙已就绪\n锁屏后可选择任一方式解锁"
                : usbCount > 0
                    ? "U 盘钥匙已绑定\n锁屏后插入 U 盘即可解锁"
                    : nfcVerified
                        ? ble.ConnectedClients > 0
                            ? $"手机通道已连接 · {ble.ConnectedClients} 台在线\nNFC 钥匙可复用现有签名链路"
                            : "手机钥匙已配对\nNFC 钥匙可复用现有签名链路"
                        : ble.ConnectedClients > 0
                            ? $"手机通道已连接 · {ble.ConnectedClients} 台在线\n锁屏后可以直接确认解锁"
                            : "手机钥匙已配对\n锁屏后可以直接确认解锁";
            readyTitle = "解锁安全链路正常";
            readyDetail = "身份、通道和 Windows 凭据均已就绪";
            readyTone = TechPalette.Success;
        }
        else if (paired == 0 && usbCount == 0)
        {
            _servicePill.SetStatus("等待配对", TechPalette.Warning);
            _heroTitle.Text = ble.ConnectedClients > 0 ? "手机已连接" : "等待钥匙配对";
            _heroDescription.Text = "先在托盘开启配对模式\n再用手机配对或绑定 U 盘";
            readyTitle = "配对尚未完成";
            readyDetail = "配对后即可完成安全链路";
            readyTone = TechPalette.Warning;
        }
        else if (!credentialSet)
        {
            _servicePill.SetStatus("还差解锁凭据", TechPalette.Warning);
            _heroTitle.Text = paired > 0 && usbCount > 0
                ? "手机与 U 盘已绑定，凭据未保存"
                : usbCount > 0
                    ? "U 盘钥匙已绑定，凭据未保存"
                    : "手机已绑定，凭据未保存";
            _heroDescription.Text = "保存 Windows 账户密码后\n才能进入自动解锁链路";
            readyTitle = "还差 Windows 解锁凭据";
            readyDetail = "保存账户密码后即可自动解锁";
            readyTone = TechPalette.Warning;
        }
        else
        {
            _servicePill.SetStatus("部分服务未就绪", TechPalette.Warning);
            _heroTitle.Text = "通道正在准备";
            _heroDescription.Text = "服务在线，但锁屏组件尚未报告就绪。";
            readyTitle = "锁屏组件尚未就绪";
            readyDetail = "服务与配对正常，等待组件报告";
            readyTone = TechPalette.Warning;
        }

        _readyCard.Title = readyTitle;
        _readyCard.Detail = readyDetail;
        _readyCard.Score = $"{trustCount} / 3";
        _readyCard.Tone = readyTone;

        _bleMetric.Value = !ble.Advertising
            ? Compact(ble.Status, 10)
            : ble.ConnectedClients > 0
                ? $"已连接 {ble.ConnectedClients}"
                : "广播中";
        _bleMetric.Tone = ble.Advertising ? TechPalette.Success : TechPalette.Danger;

        _pairedMetric.Caption = "手机 / U盘";
        _pairedMetric.Value = online ? $"{paired} / {usbCount}" : "—";
        _pairedMetric.Tone = paired > 0 || usbCount > 0 ? TechPalette.Violet : TechPalette.Muted;

        _credentialMetric.Value = !online
            ? "服务离线"
            : rejected
                ? "已被拒绝"
                : credentialSet
                    ? "已保存"
                    : "未保存";
        _credentialMetric.Tone = credentialSet && !rejected
            ? TechPalette.Success
            : rejected
                ? TechPalette.Danger
                : TechPalette.Warning;

        _pairingAction.Text = pairing is null ? "配对新设备" : "查看配对 PIN";
        _pairingAction.SubText = pairing is null
            ? "开启 5 分钟配对模式"
            : $"新请求 · {FormatPin(pairing.Pin)}";
        _devicesAction.SubText = online ? $"{paired} 台已授权" : "服务离线";
        _devicesAction.Accent = online ? TechPalette.Mint : TechPalette.Danger;
        _credentialAction.SubText = credentialSet
            ? (rejected ? "已被系统拒绝" : "已保存")
            : "Windows 密码";
        _usbAction.SubText = !online
            ? "服务离线"
            : usbCount == 0
                ? "插入 U 盘绑定"
                : $"{usbCount} 支已绑定";
        _credentialAction.Accent = rejected
            ? TechPalette.Danger
            : credentialSet
                ? TechPalette.Success
                : TechPalette.Warning;

        if (!online)
        {
            _nfcAction.SubText = "服务离线";
            _nfcAction.Accent = TechPalette.Danger;
        }
        else if (!nfcVerified)
        {
            _nfcAction.SubText = "等待手机验签";
            _nfcAction.Accent = TechPalette.Warning;
        }
        else
        {
            _nfcAction.SubText = Compact(
                string.IsNullOrWhiteSpace(status?.NfcKeyHint) ? "手机本地验签完成" : status!.NfcKeyHint,
                12);
            _nfcAction.Accent = TechPalette.Success;
        }

        _refreshAction.SubText = ble.Advertising ? "蓝牙广播中" : Compact(ble.Status, 12);
        _refreshAction.Accent = ble.Advertising ? TechPalette.Mint : TechPalette.Danger;
    }

    private void ShowNfcInfo()
    {
        TechMessageBox.Show(
            this,
            "NFC 钥匙由手机读取，并在手机本地完成验签。\n\n" +
            "电脑不读取卡片，也无法在电脑端管理钥匙列表；Windows 只显示最近一次验签通过的钥匙指纹和验证时间。\n\n" +
            "请在手机的「NFC 钥匙」页面完成绑定、重命名或删除。",
            "NFC 钥匙",
            TechMessageKind.Info);
    }

    private static string Compact(string text, int maxLength)
    {
        return text.Length <= maxLength ? text : text[..Math.Max(1, maxLength - 1)] + "…";
    }

    private static string FormatPin(string pin)
    {
        return pin.Length == 6 ? pin[..3] + " " + pin[3..] : pin;
    }
}
