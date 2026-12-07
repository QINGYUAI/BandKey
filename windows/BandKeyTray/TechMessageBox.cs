using System.Drawing;
using System.Windows.Forms;

namespace BandKeyTray;

internal enum TechMessageKind
{
    Info,
    Success,
    Warning,
    Danger
}

internal static class TechMessageBox
{
    public static DialogResult Show(
        IWin32Window? owner,
        string message,
        string title,
        TechMessageKind kind = TechMessageKind.Info,
        bool confirm = false)
    {
        var tone = kind switch
        {
            TechMessageKind.Success => TechPalette.Success,
            TechMessageKind.Warning => TechPalette.Warning,
            TechMessageKind.Danger => TechPalette.Danger,
            _ => TechPalette.Mint
        };

        // 按内容测量高度，避免长文案在扁平布局里被裁切。
        const int width = 480;
        const int textWidth = width - 26 * 2 - 32;
        var measured = TextRenderer.MeasureText(
            message,
            TechPalette.Body,
            new Size(textWidth, 2000),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        var noteHeight = Math.Clamp(measured.Height + 20, 96, 232);
        var clientHeight = 54 + 6 + 22 + 6 + noteHeight + 16 + 44;

        using var form = new TechForm(title, new Size(width, clientHeight));
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = TechPalette.Surface
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 6));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        var note = new TechNote(message, tone)
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = TechPalette.Surface
        };
        layout.Controls.Add(note, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = TechPalette.Surface,
            Margin = new Padding(0)
        };

        var ok = new TechButton
        {
            Text = confirm ? "确认" : "知道了",
            Primary = true,
            Width = 112,
            DialogResult = confirm ? DialogResult.Yes : DialogResult.OK,
            Margin = new Padding(8, 0, 0, 0)
        };
        buttons.Controls.Add(ok);

        TechButton? cancel = null;
        if (confirm)
        {
            cancel = new TechButton
            {
                Text = "取消",
                Width = 92,
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(8, 0, 0, 0)
            };
            buttons.Controls.Add(cancel);
        }

        layout.Controls.Add(buttons, 0, 3);
        form.Body.Controls.Add(layout);
        form.AcceptButton = ok;
        if (cancel is not null)
        {
            form.CancelButton = cancel;
        }

        return owner is null ? form.ShowDialog() : form.ShowDialog(owner);
    }
}
