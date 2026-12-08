using System.Drawing;
using System.Windows.Forms;

namespace BandKeyTray;

internal sealed class UsbKeysDialog : TechForm
{
    private const int BindRowHeight = 58;

    private readonly ServiceApi _api;
    private readonly TechUsbKeyList _list = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    private readonly TechButton _bind;
    private readonly TechButton _refresh;
    private readonly TechButton _delete;
    private readonly Label _count;
    private readonly TechStatusPill _statusPill = new();
    private readonly Panel _bindHost;
    private readonly RowStyle _bindRowStyle = new(SizeType.Absolute, 0);
    private readonly ComboBox _driveBox = new();
    private readonly TechField _nameField = new();
    private readonly TechButton _confirm;
    private readonly TechButton _cancel;
    private readonly List<UsbDriveInfo> _drives = new();
    private bool _busy;

    public UsbKeysDialog(ServiceApi api, IReadOnlyList<UsbKeyInfo> keys)
        : base("U 盘钥匙", new Size(760, 620))
    {
        _api = api;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = TechPalette.Background
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var kicker = new Label
        {
            Text = "USB KEY / 本地钥匙",
            AutoSize = true,
            Font = TechPalette.Caption,
            ForeColor = TechPalette.Mint,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        var heading = new Label
        {
            Text = "U 盘钥匙",
            AutoSize = true,
            Font = TechPalette.Display,
            ForeColor = TechPalette.Text,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        var subtitle = new Label
        {
            Text = "插入 U 盘后自动解锁；拔出即停止。",
            AutoSize = true,
            Font = TechPalette.Body,
            ForeColor = TechPalette.Muted,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 4, 0, 0)
        };

        var countHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = TechPalette.Background,
            Margin = new Padding(0)
        };
        _count = new Label
        {
            Text = "",
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = TechPalette.Mono,
            ForeColor = TechPalette.Dim,
            BackColor = Color.Transparent,
            Location = new Point(0, 9)
        };
        _statusPill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _statusPill.Location = new Point(countHost.Width - _statusPill.Width, 4);
        countHost.Controls.Add(_count);
        countHost.Controls.Add(_statusPill);
        countHost.Resize += (_, _) => _statusPill.Left = Math.Max(0, countHost.Width - _statusPill.Width);

        _list.SelectionChanged += (_, _) => UpdateActions();

        _driveBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _driveBox.FlatStyle = FlatStyle.Flat;
        _driveBox.Font = TechPalette.Body;
        _driveBox.BackColor = TechPalette.Field;
        _driveBox.ForeColor = TechPalette.Text;
        _driveBox.Width = 316;
        _driveBox.Margin = new Padding(0, 13, 8, 0);
        _driveBox.SelectedIndexChanged += (_, _) => UpdateNameFromDrive();

        _nameField.Width = 190;
        _nameField.Margin = new Padding(0, 7, 8, 0);
        _nameField.Input.MaxLength = 64;

        _confirm = new TechButton
        {
            Text = "确认",
            Primary = true,
            Width = 76,
            Margin = new Padding(0, 8, 8, 0)
        };
        _cancel = new TechButton
        {
            Text = "取消",
            Width = 76,
            Margin = new Padding(0, 8, 0, 0)
        };

        var bindRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = TechPalette.Background,
            Margin = new Padding(0)
        };
        bindRow.Controls.Add(_driveBox);
        bindRow.Controls.Add(_nameField);
        bindRow.Controls.Add(_confirm);
        bindRow.Controls.Add(_cancel);

        _bindHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = TechPalette.Background,
            Margin = new Padding(0),
            Visible = false
        };
        _bindHost.Controls.Add(bindRow);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = TechPalette.Background,
            Margin = new Padding(0)
        };
        var close = new TechButton
        {
            Text = "关闭",
            Width = 88,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(8, 0, 0, 0)
        };
        _delete = new TechButton
        {
            Text = "删除所选",
            Width = 112,
            Accent = TechPalette.Danger,
            Margin = new Padding(8, 0, 0, 0)
        };
        _refresh = new TechButton
        {
            Text = "刷新",
            Width = 88,
            Margin = new Padding(8, 0, 0, 0)
        };
        _bind = new TechButton
        {
            Text = "绑定 U 盘",
            Width = 112,
            Primary = true,
            Margin = new Padding(8, 0, 0, 0)
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(_delete);
        buttons.Controls.Add(_refresh);
        buttons.Controls.Add(_bind);

        layout.Controls.Add(kicker, 0, 0);
        layout.Controls.Add(heading, 0, 1);
        layout.Controls.Add(subtitle, 0, 2);
        layout.Controls.Add(countHost, 0, 3);
        layout.Controls.Add(_list, 0, 4);
        layout.Controls.Add(_bindHost, 0, 5);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(_bindRowStyle);

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 58,
            BackColor = TechPalette.Background,
            Padding = new Padding(0, 12, 0, 0)
        };
        footer.Controls.Add(buttons);

        Body.Controls.Add(layout);
        Body.Controls.Add(footer);
        CancelButton = close;

        _bind.Click += (_, _) => BeginBinding();
        _refresh.Click += async (_, _) =>
        {
            try
            {
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                ShowError("刷新失败：" + ex.Message);
            }
        };
        _delete.Click += async (_, _) =>
        {
            try
            {
                await DeleteSelectedAsync();
            }
            catch (Exception ex)
            {
                ShowError("删除失败：" + ex.Message);
            }
        };
        _confirm.Click += async (_, _) =>
        {
            try
            {
                await ConfirmBindingAsync();
            }
            catch (Exception ex)
            {
                ShowError("绑定失败：" + ex.Message);
            }
        };
        _cancel.Click += (_, _) => HideBinding();

        Fill(keys);
    }

    private void Fill(IReadOnlyList<UsbKeyInfo> keys)
    {
        _list.SetKeys(keys);
        var present = keys.Count(key => key.Present);
        _count.Text = $"USB KEYS / {keys.Count:00}";
        _statusPill.SetStatus(
            keys.Count == 0
                ? "尚未绑定"
                : present > 0
                    ? $"{keys.Count} 支钥匙 · {present} 支在位"
                    : $"{keys.Count} 支已绑定",
            keys.Count == 0 ? TechPalette.Warning : TechPalette.Mint);
        UpdateActions();
    }

    private void UpdateActions()
    {
        _delete.Enabled = !_busy && _list.SelectedKey is not null;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _bind.Enabled = !busy;
        _refresh.Enabled = !busy;
        _confirm.Enabled = !busy;
        _cancel.Enabled = !busy;
        UpdateActions();
    }

    private void BeginBinding()
    {
        if (_busy)
        {
            return;
        }

        try
        {
            var drives = UsbKeyWriter.GetRemovableDrives();
            if (drives.Count == 0)
            {
                TechMessageBox.Show(
                    this,
                    "没有可用的可移动磁盘",
                    "绑定 U 盘",
                    TechMessageKind.Warning);
                return;
            }

            _drives.Clear();
            _drives.AddRange(drives);
            _driveBox.BeginUpdate();
            _driveBox.Items.Clear();
            foreach (var drive in drives)
            {
                _driveBox.Items.Add(FormatDrive(drive));
            }

            _driveBox.EndUpdate();
            _driveBox.SelectedIndex = 0;
            _nameField.Value = drives[0].Label;
            ShowBinding();
            _nameField.Input.Focus();
            _nameField.Input.SelectAll();
        }
        catch (Exception ex)
        {
            TechMessageBox.Show(
                this,
                "无法枚举可移动磁盘：" + ex.Message,
                "绑定 U 盘",
                TechMessageKind.Danger);
        }
    }

    private void UpdateNameFromDrive()
    {
        var index = _driveBox.SelectedIndex;
        if (index >= 0 && index < _drives.Count)
        {
            _nameField.Value = _drives[index].Label;
            _nameField.Input.SelectAll();
        }
    }

    private void ShowBinding()
    {
        _bindHost.Visible = true;
        _bindRowStyle.Height = BindRowHeight;
    }

    private void HideBinding()
    {
        _bindRowStyle.Height = 0;
        _bindHost.Visible = false;
        _driveBox.Items.Clear();
        _drives.Clear();
    }

    private async Task ConfirmBindingAsync()
    {
        if (_busy)
        {
            return;
        }

        var index = _driveBox.SelectedIndex;
        if (index < 0 || index >= _drives.Count)
        {
            TechMessageBox.Show(this, "请选择要绑定的 U 盘。", "绑定 U 盘", TechMessageKind.Warning);
            return;
        }

        var drive = _drives[index];
        var name = _nameField.Value.Trim();
        if (name.Length == 0)
        {
            name = drive.Label;
        }

        var success = false;
        SetBusy(true);
        try
        {
            UsbKeyCheckInfo check;
            try
            {
                check = await _api.CheckUsbKeyAsync(drive.RootPath);
            }
            catch (Exception ex)
            {
                ShowError("无法检查 U 盘：" + ex.Message);
                return;
            }

            if (!check.Ok)
            {
                ShowError(DescribeError(check.Error, "无法读取 U 盘"));
                return;
            }

            if (check.Bound)
            {
                ShowError("此 U 盘已绑定，请先删除旧钥匙");
                return;
            }

            if (check.HasTokenFile)
            {
                var confirm = TechMessageBox.Show(
                    this,
                    "盘上已有密钥文件 usb-key.json。\n继续会替换其中的密钥，旧文件将被覆盖。",
                    "替换 U 盘密钥",
                    TechMessageKind.Warning,
                    confirm: true);
                if (confirm != DialogResult.Yes)
                {
                    return;
                }
            }

            try
            {
                UsbKeyWriter.WriteToken(drive.RootPath);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
                return;
            }

            UsbKeyRegistration registration;
            try
            {
                registration = await _api.RegisterUsbKeyAsync(drive.RootPath, name);
            }
            catch (Exception ex)
            {
                ShowError("登记失败：" + ex.Message + "\n\n盘上的令牌文件已写入，可删除后重试。");
                return;
            }

            if (!registration.Success)
            {
                ShowError(
                    DescribeError(registration.Error, "登记 U 盘钥匙失败")
                    + "\n\n盘上的令牌文件已写入，可删除后重试。");
                return;
            }

            success = true;
        }
        finally
        {
            SetBusy(false);
        }

        if (success)
        {
            HideBinding();
            await RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            Fill(await _api.GetUsbKeysAsync());
        }
        catch (Exception ex)
        {
            ShowError("读取 U 盘钥匙列表失败：" + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (_busy || _list.SelectedKey is not { } key)
        {
            return;
        }

        var confirm = TechMessageBox.Show(
            this,
            "删除后这把 U 盘将无法解锁本机；盘上的 usb-key.json 仍会保留。",
            "删除 U 盘钥匙",
            TechMessageKind.Warning,
            confirm: true);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true);
        try
        {
            await _api.DeleteUsbKeyAsync(key.KeyId);
        }
        catch (Exception ex)
        {
            ShowError("删除失败：" + ex.Message);
            return;
        }
        finally
        {
            SetBusy(false);
        }

        await RefreshAsync();
    }

    private void ShowError(string message)
    {
        TechMessageBox.Show(this, message, "U 盘钥匙", TechMessageKind.Danger);
    }

    private static string DescribeError(string? code, string fallback)
    {
        return code switch
        {
            "not_removable" => "目标不是可移动磁盘",
            "token_invalid" => "U 盘令牌无效，请重新插入后重试",
            "limit_reached" => "已达绑定上限，请先删除旧钥匙",
            "read_error" => "读取 U 盘失败，请重新插入后重试",
            "write_failed" => "写入失败，请检查 U 盘是否只读或被 BitLocker 锁定",
            _ => string.IsNullOrWhiteSpace(code) ? fallback : code
        };
    }

    private static string FormatDrive(UsbDriveInfo drive)
    {
        var root = drive.RootPath.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        var size = drive.TotalBytes >= 1024L * 1024 * 1024
            ? $"{drive.TotalBytes / (1024.0 * 1024 * 1024):0.#} GB"
            : $"{Math.Max(1, drive.TotalBytes / (1024 * 1024))} MB";
        return $"{drive.Label} · {root} · {size}";
    }
}
