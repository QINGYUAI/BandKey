using System.Drawing;
using System.Windows.Forms;

namespace BandKeyTray;

internal sealed class CredentialDialog : TechForm
{
    private readonly TechField _account = new();
    private readonly TechField _password = new(secret: true);
    private readonly TechField _confirm = new(secret: true);

    public string Account => _account.Value.Trim();
    public string Password => _password.Value;
    public string ConfirmPassword => _confirm.Value;

    public CredentialDialog() : base("解锁凭据", new Size(540, 580))
    {
        _account.Value = $"{Environment.UserDomainName}\\{Environment.UserName}";
        foreach (var field in new[] { _account, _password, _confirm })
        {
            field.Dock = DockStyle.Fill;
            field.Margin = new Padding(0);
        }

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 17,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var heading = new Label
        {
            Text = "设置解锁凭据",
            AutoSize = true,
            Font = TechPalette.HeroTitle,
            ForeColor = TechPalette.Text,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        var subtitle = new Label
        {
            Text = "锁屏后由手机签名触发自动登录，凭据仅保存在本机。",
            AutoSize = true,
            Font = TechPalette.Body,
            ForeColor = TechPalette.Muted,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 3, 0, 0)
        };

        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(subtitle, 0, 1);
        layout.Controls.Add(CreateLabel("Windows 账户"), 0, 3);
        layout.Controls.Add(_account, 0, 4);
        layout.Controls.Add(CreateLabel("Windows 登录密码"), 0, 6);
        layout.Controls.Add(_password, 0, 7);
        layout.Controls.Add(CreateLabel("确认密码"), 0, 9);
        layout.Controls.Add(_confirm, 0, 10);

        var hint = new TechNote(
            "必须填写登录 Windows 时使用的账户密码；\nWindows Hello PIN、指纹和人脸不能用于后台解锁。",
            TechPalette.Warning)
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = TechPalette.Surface
        };
        layout.Controls.Add(hint, 0, 12);

        var security = new Label
        {
            Text = "凭据由 DPAPI 在本机加密，仅通过本机回环管道提交，不经过手机。",
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = TechPalette.BodySmall,
            ForeColor = TechPalette.Dim,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 0)
        };
        layout.Controls.Add(security, 0, 14);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };
        var ok = new TechButton
        {
            Text = "验证并保存",
            Primary = true,
            Width = 132,
            DialogResult = DialogResult.OK,
            Margin = new Padding(8, 0, 0, 0)
        };
        var cancel = new TechButton
        {
            Text = "取消",
            Width = 88,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(8, 0, 0, 0)
        };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons, 0, 16);

        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        Body.Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => _password.Input.Focus();
    }

    private static Label CreateLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            Font = TechPalette.BodyBold,
            ForeColor = TechPalette.Text,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 6)
        };
    }
}
