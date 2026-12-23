using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BandKeyTray;

internal static class TechPalette
{
    public static Color Background => TechAppearance.Palette.Background;
    public static Color BackgroundSoft => TechAppearance.Palette.BackgroundSoft;
    public static Color Surface => TechAppearance.Palette.Surface;
    public static Color SurfaceAlt => TechAppearance.Palette.SurfaceAlt;
    public static Color Field => TechAppearance.Palette.Field;
    public static Color Border => TechAppearance.Palette.Border;
    public static Color BorderSoft => TechAppearance.Palette.BorderSoft;
    public static Color Mint => TechAppearance.Palette.Mint;
    public static Color MintDeep => TechAppearance.Palette.MintDeep;
    public static Color Cyan => TechAppearance.Palette.Cyan;
    public static Color CyanDeep => TechAppearance.Palette.CyanDeep;
    public static Color Violet => TechAppearance.Palette.Violet;
    public static Color VioletBright => TechAppearance.Palette.VioletBright;
    public static Color Text => TechAppearance.Palette.Text;
    public static Color Muted => TechAppearance.Palette.Muted;
    public static Color Dim => TechAppearance.Palette.Dim;
    public static Color Success => TechAppearance.Palette.Success;
    public static Color Warning => TechAppearance.Palette.Warning;
    public static Color Danger => TechAppearance.Palette.Danger;
    public static Color Ready => TechAppearance.Palette.Ready;
    public static Color Identity => TechAppearance.Palette.Identity;
    public static Color Waiting => TechAppearance.Palette.Waiting;
    public static Color AccentInk => TechAppearance.Palette.AccentInk;
    public static Color AccentSoft => TechAppearance.Palette.AccentSoft;

    public static readonly Font Body = new("Microsoft YaHei UI", 9.5f);
    public static readonly Font BodyBold = new("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
    public static readonly Font BodySmall = new("Microsoft YaHei UI", 8.75f);
    public static readonly Font Caption = new("Consolas", 8.25f, FontStyle.Bold);
    public static readonly Font Title = new("Microsoft YaHei UI", 12f, FontStyle.Bold);
    public static readonly Font Display = new("Microsoft YaHei UI", 16f, FontStyle.Bold);
    public static readonly Font Mono = new("Consolas", 9f);
    public static readonly Font MonoSmall = new("Consolas", 8.25f);
    public static readonly Font Pin = new("Consolas", 30f, FontStyle.Bold);
    public static readonly Font HeroTitle = new("Microsoft YaHei UI", 20f, FontStyle.Bold);
    public static readonly Font SectionTitle = new("Microsoft YaHei UI", 8.75f, FontStyle.Bold);
    public static readonly Font Micro = new("Microsoft YaHei UI", 7.5f);
    public static readonly Font SmallBold = new("Microsoft YaHei UI", 8.25f, FontStyle.Bold);
    public static readonly Font MetricCaption = new("Microsoft YaHei UI", 8.25f);
    public static readonly Font MetricValue = new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
    public static readonly Font Chevron = new("Segoe UI", 14f);
    public static readonly Font Button = new("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
}

internal static class TechTokens
{
    // 圆角
    public const int RadiusWindow = 14;
    public const int RadiusCard = 16;
    public const int RadiusCardCompact = 15;
    public const int RadiusButton = 15;
    public const int RadiusButtonSmall = 12;
    public const int RadiusField = 12;
    public const int RadiusPlate = 10;

    // 4px 间距刻度
    public const int Space1 = 4;
    public const int Space2 = 8;
    public const int Space3 = 12;
    public const int Space4 = 16;
    public const int Space5 = 20;
    public const int Space6 = 24;

    // 微交互
    public const float HoverRadius = 150f;
    public const int HairlineAlpha = 44;
    public const float MagnetMaxX = 2.5f;
    public const float MagnetMaxY = 1.6f;

    public static int SpotlightAlpha => TechAppearance.Current == TechTheme.Dawn ? 22 : 30;
    public const int PrimarySpotlightAlpha = 46;

    public static Color HairlineColor => TechAppearance.Current == TechTheme.Dawn
        ? TechPalette.Mint
        : TechPalette.Text;
}

internal static class TechMotion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(
        uint uiAction,
        uint uiParam,
        out int pvParam,
        uint fWinIni);

    public static bool Enabled
    {
        get
        {
            try
            {
                return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0)
                       && enabled != 0;
            }
            catch
            {
                return true;
            }
        }
    }

    public static float EaseOutCubic(float value)
    {
        var t = Math.Clamp(value, 0f, 1f);
        var inverse = 1f - t;
        return 1f - inverse * inverse * inverse;
    }

    public static float EaseOutBack(float value)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        var t = Math.Clamp(value, 0f, 1f) - 1f;
        return 1f + c3 * t * t * t + c1 * t * t;
    }

    /// <summary>指针相对控件中心的偏移换算为磁吸位移（像素），最大不超过 token 上限。</summary>
    public static PointF MagneticTarget(Point pointer, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return PointF.Empty;
        }

        var nx = Math.Clamp((pointer.X - width / 2f) / (width / 2f), -1f, 1f);
        var ny = Math.Clamp((pointer.Y - height / 2f) / (height / 2f), -1f, 1f);
        return new PointF(nx * TechTokens.MagnetMaxX, ny * TechTokens.MagnetMaxY);
    }
}

internal static class TechDraw
{
    /// <summary>
    /// 先铺满控件矩形，避免圆角外侧露出未绘制的黑色区域。
    /// </summary>
    public static void FillBackdrop(Graphics graphics, Control control)
    {
        using var brush = new SolidBrush(BackdropColor(control));
        graphics.FillRectangle(brush, control.ClientRectangle);
    }

    public static Color BackdropColor(Control control)
    {
        for (var parent = control.Parent; parent != null; parent = parent.Parent)
        {
            if (parent is TechCard card)
            {
                return card.CardColor;
            }

            var color = parent.BackColor;
            if (color.A == 255 && color != Color.Transparent)
            {
                return color;
            }
        }

        return TechPalette.Surface;
    }

    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (diameter <= 1f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color Blend(Color from, Color to, float amount)
    {
        var t = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(from.A + (to.A - from.A) * t),
            (int)Math.Round(from.R + (to.R - from.R) * t),
            (int)Math.Round(from.G + (to.G - from.G) * t),
            (int)Math.Round(from.B + (to.B - from.B) * t));
    }

    public static Color Alpha(Color color, int alpha)
    {
        return Color.FromArgb(Math.Clamp(alpha, 0, 255), color);
    }

    public static void DrawShield(Graphics graphics, Pen pen, RectangleF rect, bool check = false)
    {
        var left = rect.Left;
        var top = rect.Top;
        var width = rect.Width;
        var height = rect.Height;
        using var path = new GraphicsPath();
        path.AddLine(left + width * 0.5f, top, left + width, top + height * 0.2f);
        path.AddLine(left + width, top + height * 0.2f, left + width, top + height * 0.48f);
        path.AddBezier(
            left + width, top + height * 0.48f,
            left + width, top + height * 0.72f,
            left + width * 0.82f, top + height * 0.91f,
            left + width * 0.5f, top + height);
        path.AddBezier(
            left + width * 0.5f, top + height,
            left + width * 0.18f, top + height * 0.91f,
            left, top + height * 0.72f,
            left, top + height * 0.48f);
        path.AddLine(left, top + height * 0.48f, left, top + height * 0.2f);
        path.CloseFigure();
        graphics.DrawPath(pen, path);

        if (!check)
        {
            return;
        }

        graphics.DrawLine(
            pen,
            left + width * 0.3f, top + height * 0.48f,
            left + width * 0.46f, top + height * 0.63f);
        graphics.DrawLine(
            pen,
            left + width * 0.46f, top + height * 0.63f,
            left + width * 0.72f, top + height * 0.35f);
    }

    /// <summary>裁剪到圆角路径内绘制径向追光，光晕中心跟随指针。</summary>
    public static void DrawSpotlight(
        Graphics graphics,
        GraphicsPath clipPath,
        PointF center,
        float radius,
        Color color,
        int alpha)
    {
        if (alpha <= 0 || clipPath.PointCount == 0)
        {
            return;
        }

        var state = graphics.Save();
        try
        {
            graphics.SetClip(clipPath, CombineMode.Intersect);
            using var glowPath = new GraphicsPath();
            glowPath.AddEllipse(center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            using var brush = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb(Math.Clamp(alpha, 0, 255), color),
                SurroundColors = new[] { Color.FromArgb(0, color) }
            };
            graphics.FillPath(brush, glowPath);
        }
        finally
        {
            graphics.Restore(state);
        }
    }

    /// <summary>沿圆角表面顶部内侧绘制向两端渐隐的高光细线，提供克制的材质层级。</summary>
    public static void DrawTopHairline(
        Graphics graphics,
        GraphicsPath clipPath,
        RectangleF bounds,
        Color color,
        int alpha)
    {
        if (alpha <= 0 || bounds.Width <= 4f)
        {
            return;
        }

        var state = graphics.Save();
        try
        {
            graphics.SetClip(clipPath, CombineMode.Intersect);
            var strip = new RectangleF(bounds.X, bounds.Y + 0.5f, bounds.Width, 1.5f);
            using var brush = new LinearGradientBrush(strip, color, color, LinearGradientMode.Horizontal);
            brush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Alpha(color, 0), Alpha(color, alpha), Alpha(color, 0) },
                Positions = new[] { 0f, 0.5f, 1f }
            };
            graphics.FillRectangle(brush, strip);
        }
        finally
        {
            graphics.Restore(state);
        }
    }
}

/// <summary>
/// 卡片/按钮的指针追光状态：递归订阅自身与子控件的鼠标移动，缓动光晕位置与强度，
/// 离开后淡出并停止定时器；空闲时不产生任何开销。
/// </summary>
internal sealed class TechHoverSpotlight : IDisposable
{
    private readonly Control _owner;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private PointF _target;
    private PointF _position;
    private float _amount;
    private bool _hover;
    private bool _positioned;
    private bool _disposed;

    public TechHoverSpotlight(Control owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _timer.Tick += (_, _) => Step();
        Hook(_owner);
        _owner.ControlAdded += OnOwnerControlAdded;
        _owner.HandleCreated += OnOwnerHandleCreated;
    }

    public void Paint(Graphics graphics, GraphicsPath clipPath, Color color, int alpha)
    {
        if (_amount <= 0.01f || alpha <= 0)
        {
            return;
        }

        TechDraw.DrawSpotlight(
            graphics,
            clipPath,
            _position,
            TechTokens.HoverRadius,
            color,
            (int)Math.Round(alpha * _amount));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        _owner.ControlAdded -= OnOwnerControlAdded;
        _owner.HandleCreated -= OnOwnerHandleCreated;
        Unhook(_owner);
    }

    private void OnOwnerControlAdded(object? sender, ControlEventArgs e) => Hook(e.Control);

    private void OnOwnerHandleCreated(object? sender, EventArgs e) => Hook(_owner);

    private void Hook(Control? control)
    {
        if (_disposed || control is null)
        {
            return;
        }

        control.MouseMove -= OnChildMouseMove;
        control.MouseMove += OnChildMouseMove;
        control.MouseLeave -= OnChildMouseLeave;
        control.MouseLeave += OnChildMouseLeave;
        foreach (Control child in control.Controls)
        {
            Hook(child);
        }
    }

    private void Unhook(Control? control)
    {
        if (control is null)
        {
            return;
        }

        control.MouseMove -= OnChildMouseMove;
        control.MouseLeave -= OnChildMouseLeave;
        foreach (Control child in control.Controls)
        {
            Unhook(child);
        }
    }

    private void OnChildMouseMove(object? sender, MouseEventArgs e)
    {
        if (_owner.IsDisposed || sender is not Control control)
        {
            return;
        }

        Track(_owner.PointToClient(control.PointToScreen(e.Location)));
    }

    private void OnChildMouseLeave(object? sender, EventArgs e)
    {
        if (_owner.IsDisposed)
        {
            return;
        }

        // 在卡片内部子控件之间移动时父控件也会收到 MouseLeave；以真实光标位置判断。
        if (_owner.ClientRectangle.Contains(_owner.PointToClient(Cursor.Position)))
        {
            return;
        }

        _hover = false;
        if (!TechMotion.Enabled)
        {
            _amount = 0f;
            _owner.Invalidate();
            return;
        }

        StartTimer();
    }

    private void Track(Point point)
    {
        _target = point;
        if (!_positioned)
        {
            _position = point;
            _positioned = true;
        }

        _hover = true;
        if (!TechMotion.Enabled)
        {
            _amount = 1f;
            _position = point;
            _owner.Invalidate();
            return;
        }

        StartTimer();
    }

    private void StartTimer()
    {
        if (_disposed)
        {
            return;
        }

        _timer.Stop();
        _timer.Start();
    }

    private void Step()
    {
        if (_disposed || _owner.IsDisposed)
        {
            _timer.Stop();
            return;
        }

        var targetAmount = _hover ? 1f : 0f;
        _amount += (targetAmount - _amount) * 0.24f;
        _position = new PointF(
            _position.X + (_target.X - _position.X) * 0.36f,
            _position.Y + (_target.Y - _position.Y) * 0.36f);
        var settled = Math.Abs(targetAmount - _amount) < 0.012f
            && (!_hover
                || (Math.Abs(_target.X - _position.X) < 0.6f
                    && Math.Abs(_target.Y - _position.Y) < 0.6f));
        if (settled)
        {
            _amount = targetAmount;
            if (_hover)
            {
                _position = _target;
            }

            _timer.Stop();
        }

        // 透明子控件会以父级背景作为底，需要连同子控件一起重绘才能刷新光晕。
        if (_owner.Controls.Count > 0)
        {
            _owner.Invalidate(true);
        }
        else
        {
            _owner.Invalidate();
        }
    }
}

internal class TechForm : Form
{
    private const int WmNcLButtonDown = 0xA1;
    private const int HtCaption = 0x2;
    private readonly System.Windows.Forms.Timer _showTimer = new() { Interval = 15 };
    private System.Diagnostics.Stopwatch? _showWatch;
    private Point _showTarget;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected internal Panel Body { get; }

    public TechForm(string title, Size clientSize)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        FormBorderStyle = FormBorderStyle.None;
        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = clientSize;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = TechPalette.Surface;
        ForeColor = TechPalette.Text;
        Font = TechPalette.Body;
#if DEBUG
        ShowInTaskbar = true;
#else
        ShowInTaskbar = false;
#endif
        MaximizeBox = false;
        MinimizeBox = false;
        KeyPreview = true;
        Padding = new Padding(1);
        DoubleBuffered = true;

        _showTimer.Tick += (_, _) => StepShowAnimation();

        var titleBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 54,
            BackColor = TechPalette.Surface,
            Cursor = Cursors.SizeAll
        };
        titleBar.Paint += (_, e) =>
        {
            using var divider = new Pen(TechPalette.BorderSoft);
            e.Graphics.DrawLine(divider, 0, titleBar.Height - 1, titleBar.Width, titleBar.Height - 1);
        };

        var brandMark = new Panel
        {
            Size = new Size(26, 26),
            Location = new Point(20, 14),
            BackColor = TechPalette.Surface,
            Cursor = Cursors.SizeAll
        };
        brandMark.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(TechPalette.Surface);
            using var plate = TechDraw.RoundedRect(new RectangleF(0.5f, 0.5f, 24.5f, 24.5f), 8f);
            using var fill = new SolidBrush(TechPalette.Mint);
            e.Graphics.FillPath(fill, plate);
            using var shield = new Pen(TechPalette.AccentInk, 1.5f);
            TechDraw.DrawShield(e.Graphics, shield, new RectangleF(7f, 5.5f, 12f, 14.5f));
        };

        var brand = new Label
        {
            Text = "BandKey",
            AutoSize = true,
            Font = TechPalette.Body,
            ForeColor = TechPalette.Text,
            BackColor = Color.Transparent,
            Location = new Point(54, 15)
        };
        var titleLabel = new Label
        {
            Text = title,
            AutoSize = true,
            Font = TechPalette.BodySmall,
            ForeColor = TechPalette.Muted,
            BackColor = Color.Transparent,
            Location = new Point(
                54 + TextRenderer.MeasureText(brand.Text, brand.Font).Width + 10,
                17)
        };

        var closeHost = new Panel
        {
            Dock = DockStyle.Right,
            Width = 54,
            BackColor = Color.Transparent
        };
        var close = new Label
        {
            Text = "✕",
            AutoSize = false,
            Size = new Size(32, 30),
            Location = new Point(10, 12),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 10f),
            ForeColor = TechPalette.Muted,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand
        };
        close.MouseEnter += (_, _) => close.ForeColor = TechPalette.Danger;
        close.MouseLeave += (_, _) => close.ForeColor = TechPalette.Muted;
        close.Click += (_, _) => Close();
        closeHost.Controls.Add(close);

        MouseEventHandler beginDrag = (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            ReleaseCapture();
            SendMessage(Handle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        };
        titleBar.MouseDown += beginDrag;
        brandMark.MouseDown += beginDrag;
        brand.MouseDown += beginDrag;
        titleLabel.MouseDown += beginDrag;

        Body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = TechPalette.Surface,
            Padding = new Padding(26, 6, 26, 22)
        };

        Controls.Add(Body);
        Controls.Add(titleBar);
        titleBar.Controls.Add(brandMark);
        titleBar.Controls.Add(brand);
        titleBar.Controls.Add(titleLabel);
        titleBar.Controls.Add(closeHost);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ClassStyle |= 0x20000;
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            var surface = TechPalette.Surface;
            var luminance = 0.299 * surface.R + 0.587 * surface.G + 0.114 * surface.B;
            var dark = luminance < 128 ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            var rounded = 2;
            DwmSetWindowAttribute(Handle, 33, ref rounded, sizeof(int));
        }
        catch
        {
            // 旧版 Windows 没有 DWM 圆角属性，保持默认边角即可。
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!TechMotion.Enabled)
        {
            Opacity = 1;
            return;
        }

        _showTarget = Location;
        Location = new Point(_showTarget.X, _showTarget.Y + 10);
        Opacity = 0.01;
        _showWatch = System.Diagnostics.Stopwatch.StartNew();
        _showTimer.Start();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && CancelButton is not null)
        {
            CancelButton.PerformClick();
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _showTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private void StepShowAnimation()
    {
        var watch = _showWatch;
        if (watch is null)
        {
            _showTimer.Stop();
            return;
        }

        var progress = Math.Clamp((float)watch.Elapsed.TotalMilliseconds / 210f, 0f, 1f);
        var eased = TechMotion.EaseOutCubic(progress);
        Opacity = 0.01 + eased * 0.99;
        Location = new Point(_showTarget.X, _showTarget.Y + (int)Math.Round(10f * (1f - eased)));
        if (progress >= 1f)
        {
            Opacity = 1;
            Location = _showTarget;
            _showWatch = null;
            _showTimer.Stop();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        TechDraw.FillBackdrop(e.Graphics, this);

        var borderRect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = TechDraw.RoundedRect(borderRect, TechTokens.RadiusWindow);
        using var border = new Pen(TechPalette.BorderSoft);
        e.Graphics.DrawPath(border, path);
    }
}

internal sealed class TechField : Panel
{
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 15 };
    private bool _focused;
    private float _focusAmount;

    public TextBox Input { get; }

    public string Value
    {
        get => Input.Text;
        set => Input.Text = value;
    }

    public TechField(bool secret = false)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);

        Height = 44;
        BackColor = Color.Transparent;
        _animation.Tick += (_, _) =>
        {
            var target = _focused ? 1f : 0f;
            _focusAmount += (target - _focusAmount) * 0.32f;
            if (Math.Abs(target - _focusAmount) < 0.015f)
            {
                _focusAmount = target;
                _animation.Stop();
            }

            Invalidate();
        };

        Input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = TechPalette.Field,
            ForeColor = TechPalette.Text,
            Font = TechPalette.Body,
            UseSystemPasswordChar = secret,
            AutoSize = false
        };
        Input.GotFocus += (_, _) =>
        {
            _focused = true;
            StartAnimation();
        };
        Input.LostFocus += (_, _) =>
        {
            _focused = false;
            StartAnimation();
        };
        Controls.Add(Input);
        Resize += (_, _) => LayoutInput();
        LayoutInput();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animation.Dispose();
        }

        base.Dispose(disposing);
    }

    private void StartAnimation()
    {
        if (!TechMotion.Enabled)
        {
            _focusAmount = _focused ? 1f : 0f;
            Invalidate();
            return;
        }

        _animation.Stop();
        _animation.Start();
        Invalidate();
    }

    private void LayoutInput()
    {
        Input.Left = 14;
        Input.Width = Math.Max(10, Width - 28);
        Input.Top = Math.Max(4, (Height - Input.PreferredHeight) / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        TechDraw.FillBackdrop(e.Graphics, this);
        var rect = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        using var path = TechDraw.RoundedRect(rect, 12f);
        using var fill = new SolidBrush(TechPalette.Field);
        e.Graphics.FillPath(fill, path);
        using var border = new Pen(
            TechDraw.Blend(
                TechPalette.BorderSoft,
                TechDraw.Alpha(TechPalette.Mint, 220),
                _focusAmount),
            1f);
        e.Graphics.DrawPath(border, path);
    }
}

internal sealed class TechButton : Button
{
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 15 };
    private readonly TechHoverSpotlight _spotlight;
    private bool _hover;
    private bool _pressed;
    private float _hoverAmount;
    private float _pressAmount;
    private PointF _magnetTarget;
    private float _magnetX;
    private float _magnetY;

    public bool Primary { get; set; }
    public Color? Accent { get; set; }

    public TechButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
        ForeColor = TechPalette.Text;
        Font = TechPalette.Button;
        Cursor = Cursors.Hand;
        Height = 42;
        UseVisualStyleBackColor = false;
        TabStop = true;
        _animation.Tick += (_, _) => StepAnimation();
        _spotlight = new TechHoverSpotlight(this);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        StartAnimation();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseMove(MouseEventArgs mevent)
    {
        base.OnMouseMove(mevent);
        _magnetTarget = TechMotion.MagneticTarget(mevent.Location, Width, Height);
        if (TechMotion.Enabled)
        {
            StartAnimation();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        _magnetTarget = PointF.Empty;
        StartAnimation();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        _pressed = true;
        StartAnimation();
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        StartAnimation();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _spotlight.Dispose();
            _animation.Dispose();
        }

        base.Dispose(disposing);
    }

    private void StartAnimation()
    {
        if (!TechMotion.Enabled)
        {
            _hoverAmount = _hover ? 1f : 0f;
            _pressAmount = _pressed ? 1f : 0f;
            _magnetX = _magnetTarget.X;
            _magnetY = _magnetTarget.Y;
            Invalidate();
            return;
        }

        _animation.Stop();
        _animation.Start();
        Invalidate();
    }

    private void StepAnimation()
    {
        var hoverTarget = _hover && Enabled ? 1f : 0f;
        var pressTarget = _pressed && Enabled ? 1f : 0f;
        _hoverAmount += (hoverTarget - _hoverAmount) * 0.34f;
        _pressAmount += (pressTarget - _pressAmount) * 0.42f;
        _magnetX += (_magnetTarget.X - _magnetX) * 0.3f;
        _magnetY += (_magnetTarget.Y - _magnetY) * 0.3f;

        if (Math.Abs(hoverTarget - _hoverAmount) < 0.015f
            && Math.Abs(pressTarget - _pressAmount) < 0.015f
            && Math.Abs(_magnetTarget.X - _magnetX) < 0.08f
            && Math.Abs(_magnetTarget.Y - _magnetY) < 0.08f)
        {
            _hoverAmount = hoverTarget;
            _pressAmount = pressTarget;
            _magnetX = _magnetTarget.X;
            _magnetY = _magnetTarget.Y;
            _animation.Stop();
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        TechDraw.FillBackdrop(e.Graphics, this);
        var scale = 1f - _pressAmount * 0.02f;
        e.Graphics.TranslateTransform(Width / 2f, Height / 2f);
        e.Graphics.ScaleTransform(scale, scale);
        e.Graphics.TranslateTransform(-Width / 2f, -Height / 2f);

        var rect = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        using var path = TechDraw.RoundedRect(rect, TechTokens.RadiusButtonSmall);
        var accent = Accent ?? TechPalette.Mint;
        Color textColor;

        if (Primary && Enabled)
        {
            var fillColor = TechDraw.Blend(
                TechPalette.Mint,
                TechPalette.MintDeep,
                _hoverAmount * 0.2f + _pressAmount * 0.18f);
            using var fill = new SolidBrush(fillColor);
            e.Graphics.FillPath(fill, path);
            textColor = TechPalette.AccentInk;
            _spotlight.Paint(e.Graphics, path, Color.White, TechTokens.PrimarySpotlightAlpha);
        }
        else
        {
            var fillColor = TechDraw.Blend(
                TechPalette.Field,
                TechPalette.SurfaceAlt,
                Enabled ? _hoverAmount : 0f);
            using var fill = new SolidBrush(fillColor);
            e.Graphics.FillPath(fill, path);
            using var border = new Pen(
                Enabled
                    ? TechDraw.Blend(
                        TechPalette.BorderSoft,
                        TechDraw.Alpha(accent, 150),
                        _hoverAmount)
                    : TechPalette.BorderSoft);
            e.Graphics.DrawPath(border, path);
            textColor = Enabled
                ? (Accent.HasValue
                    ? accent
                    : TechDraw.Blend(TechPalette.Text, TechPalette.Mint, _hoverAmount))
                : TechPalette.Dim;
            _spotlight.Paint(e.Graphics, path, accent, TechTokens.SpotlightAlpha);
        }

        var textRect = Rectangle.Round(rect);
        textRect.Offset((int)Math.Round(_magnetX), (int)Math.Round(_magnetY));
        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            textRect,
            textColor,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding);
    }
}

internal sealed class TechProgress : Control
{
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 15 };
    private float _target = 1f;
    private float _display = 1f;

    public float Value
    {
        get => _target;
        set
        {
            _target = Math.Clamp(value, 0f, 1f);
            if (!TechMotion.Enabled || !IsHandleCreated)
            {
                _display = _target;
                Invalidate();
                return;
            }

            _animation.Stop();
            _animation.Start();
            Invalidate();
        }
    }

    public TechProgress()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        Height = 7;
        _animation.Tick += (_, _) =>
        {
            _display += (_target - _display) * 0.22f;
            if (Math.Abs(_target - _display) < 0.0025f)
            {
                _display = _target;
                _animation.Stop();
            }

            Invalidate();
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animation.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        TechDraw.FillBackdrop(e.Graphics, this);
        var track = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = TechDraw.RoundedRect(track, Height / 2f))
        using (var trackFill = new SolidBrush(TechPalette.SurfaceAlt))
        {
            e.Graphics.FillPath(trackFill, path);
        }

        if (_display <= 0f || Width <= 2)
        {
            return;
        }

        var width = Math.Max(Height, (Width - 1f) * _display);
        var bar = new RectangleF(0.5f, 0.5f, width, Height - 1.5f);
        using var barPath = TechDraw.RoundedRect(bar, Height / 2f);
        using var fill = new SolidBrush(TechPalette.Mint);
        e.Graphics.FillPath(fill, barPath);
    }
}

internal sealed class TechNote : Panel
{
    private readonly Label _label;
    private Color _tone;

    public string NoteText
    {
        get => _label.Text;
        set => _label.Text = value;
    }

    public Color Tone
    {
        get => _tone;
        set
        {
            _tone = value;
            _label.ForeColor = value;
            Invalidate();
        }
    }

    public TechNote(string text, Color tone)
    {
        _tone = tone;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = TechPalette.Surface;
        Padding = new Padding(18, 10, 14, 10);

        _label = new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = tone,
            BackColor = Color.Transparent,
            Font = TechPalette.Body
        };
        Controls.Add(_label);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        TechDraw.FillBackdrop(e.Graphics, this);
        var rect = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        using var path = TechDraw.RoundedRect(rect, 12f);
        using var fill = new SolidBrush(TechDraw.Blend(TechPalette.SurfaceAlt, _tone, 0.09f));
        e.Graphics.FillPath(fill, path);
        using var bar = new SolidBrush(_tone);
        e.Graphics.FillRectangle(bar, 7, 12, 3, Height - 24);
    }
}

internal sealed class TechMenuRenderer : ToolStripProfessionalRenderer
{
    public TechMenuRenderer() : base(new TechMenuColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(TechPalette.Surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(TechPalette.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(TechPalette.Surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected)
        {
            return;
        }

        var rect = new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2);
        using var path = TechDraw.RoundedRect(rect, 8f);
        using var fill = new SolidBrush(TechPalette.AccentSoft);
        e.Graphics.FillPath(fill, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (!e.Item.Enabled)
        {
            e.TextColor = TechPalette.Dim;
        }
        else if (e.Item.Selected)
        {
            e.TextColor = TechPalette.Mint;
        }
        else if (e.Item.ForeColor != Color.Empty &&
                 e.Item.ForeColor != SystemColors.ControlText &&
                 e.Item.ForeColor != SystemColors.WindowText)
        {
            e.TextColor = e.Item.ForeColor;
        }
        else
        {
            e.TextColor = TechPalette.Text;
        }

        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(TechPalette.BorderSoft);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
    }
}

internal sealed class TechMenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => TechPalette.Surface;
    public override Color ImageMarginGradientBegin => TechPalette.Surface;
    public override Color ImageMarginGradientMiddle => TechPalette.Surface;
    public override Color ImageMarginGradientEnd => TechPalette.Surface;
    public override Color MenuBorder => TechPalette.Border;
    public override Color MenuItemBorder => TechPalette.Mint;
    public override Color MenuItemSelected => TechPalette.SurfaceAlt;
    public override Color SeparatorDark => TechPalette.BorderSoft;
    public override Color SeparatorLight => TechPalette.BorderSoft;
}

internal static class TechIconFactory
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon CreateTrayIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            var bounds = new RectangleF(3, 3, 26, 26);
            using var disc = new GraphicsPath();
            disc.AddEllipse(bounds);
            using var fill = new SolidBrush(TechPalette.Mint);
            graphics.FillPath(fill, disc);

            using var shield = new Pen(TechPalette.AccentInk, 1.9f)
            {
                LineJoin = LineJoin.Round
            };
            TechDraw.DrawShield(graphics, shield, new RectangleF(11f, 8.5f, 10f, 13f), check: true);
        }

        var iconHandle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(iconHandle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(iconHandle);
        }
    }
}
