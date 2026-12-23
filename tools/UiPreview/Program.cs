using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Windows.Forms;

namespace BandKeyUiPreview;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var which = args.Length > 0 ? args[0] : "credential";
        var output = args.Length > 1
            ? args[1]
            : Path.Combine(Path.GetTempPath(), $"bandkey-{which}.png");
        var theme = args.Length > 2 ? args[2] : "";
        var hover = args.Length > 3 && string.Equals(args[3], "hover", StringComparison.OrdinalIgnoreCase);
        var assembly = Assembly.Load("BandKeyTray");
        if (!string.IsNullOrWhiteSpace(theme))
        {
            ApplyTheme(assembly, theme);
        }

        using var form = CreateForm(assembly, which);
        form.TopMost = true;
        var timer = new System.Windows.Forms.Timer { Interval = 1400 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (hover)
            {
                ApplyHover(form);
            }

            Capture(form, output);
            form.Close();
        };
        form.Shown += (_, _) =>
        {
            form.Activate();
            form.BringToFront();
            timer.Start();
        };
        Application.Run(form);
    }

    private static void ApplyTheme(Assembly assembly, string theme)
    {
        var appearance = assembly.GetType("BandKeyTray.TechAppearance", true)!;
        var themeType = assembly.GetType("BandKeyTray.TechTheme", true)!;
        var value = Enum.Parse(themeType, theme, ignoreCase: true);
        var field = appearance.GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
        field.SetValue(null, value);
    }

    // 预览追光/磁吸态：把各控件的鼠标追光状态设为固定位置与强度，再触发重绘。
    private static void ApplyHover(Control root)
    {
        foreach (Control child in root.Controls)
        {
            ApplyHover(child);
        }

        var type = root.GetType();
        var spotField = type.GetField("_spotlight", BindingFlags.Instance | BindingFlags.NonPublic);
        if (spotField?.GetValue(root) is { } spot)
        {
            SetPrivate(spot, "_hover", true);
            SetPrivate(spot, "_positioned", true);
            SetPrivate(spot, "_amount", 1f);
            var position = new PointF(root.Width * 0.68f, root.Height * 0.32f);
            SetPrivate(spot, "_position", position);
            SetPrivate(spot, "_target", position);
            root.Invalidate(true);
        }

        var magnetX = type.GetField("_magnetX", BindingFlags.Instance | BindingFlags.NonPublic);
        var magnetY = type.GetField("_magnetY", BindingFlags.Instance | BindingFlags.NonPublic);
        var hoverAmount = type.GetField("_hoverAmount", BindingFlags.Instance | BindingFlags.NonPublic);
        if (magnetX is not null && magnetY is not null && hoverAmount is not null)
        {
            magnetX.SetValue(root, 2f);
            magnetY.SetValue(root, -1f);
            hoverAmount.SetValue(root, 1f);
            root.Invalidate();
        }
    }

    private static void SetPrivate(object target, string name, object value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        field?.SetValue(target, value);
    }

    private static Form CreateForm(Assembly assembly, string which)
    {
        return which switch
        {
            "pairing" => CreatePairing(assembly),
            "devices" => CreateDevices(assembly),
            "popover" => CreatePopover(assembly),
            _ => (Form)Activator.CreateInstance(
                assembly.GetType("BandKeyTray.CredentialDialog", true)!,
                nonPublic: true)!
        };
    }

    private static Form CreatePopover(Assembly assembly)
    {
        var apiType = assembly.GetType("BandKeyTray.ServiceApi", true)!;
        var api = Activator.CreateInstance(apiType, nonPublic: true)!;
        var stateType = assembly.GetType("BandKeyTray.BleUiState", true)!;
        var state = Activator.CreateInstance(stateType, "蓝牙广播中", true, 0)!;
        var stateFactoryType = typeof(Func<>).MakeGenericType(stateType);
        var stateFactory = Expression.Lambda(
            stateFactoryType,
            Expression.Constant(state, stateType)).Compile();
        Action noOp = static () => { };
        var popoverType = assembly.GetType("BandKeyTray.TrayPopoverForm", true)!;
        return (Form)Activator.CreateInstance(
            popoverType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: new object[]
            {
                api,
                stateFactory,
                noOp,
                noOp,
                noOp,
                noOp,
                noOp,
                noOp,
                noOp,
                noOp
            },
            culture: null)!;
    }

    private static Form CreatePairing(Assembly assembly)
    {
        var infoType = assembly.GetType("BandKeyTray.PairingInfo", true)!;
        var now = DateTimeOffset.UtcNow;
        var info = Activator.CreateInstance(
            infoType,
            "Pixel 9 Pro",
            "481926",
            now,
            now.AddMinutes(5),
            "A1B2-C3D4-E5F6-7890")!;
        return (Form)Activator.CreateInstance(
            assembly.GetType("BandKeyTray.PairingDialog", true)!,
            info)!;
    }

    private static Form CreateDevices(Assembly assembly)
    {
        var apiType = assembly.GetType("BandKeyTray.ServiceApi", true)!;
        var api = Activator.CreateInstance(apiType, nonPublic: true)!;
        var infoType = assembly.GetType("BandKeyTray.DeviceInfo", true)!;
        var listType = typeof(List<>).MakeGenericType(infoType);
        var list = (IList)Activator.CreateInstance(listType)!;
        var now = DateTimeOffset.UtcNow;
        list.Add(Activator.CreateInstance(
            infoType, "7C4A-19E2-88B0", "Pixel 9 Pro", now.AddDays(-3), null, false)!);
        list.Add(Activator.CreateInstance(
            infoType, "A19F-20C4-1D77", "Xiaomi 15", now.AddDays(-1), null, false)!);

        return (Form)Activator.CreateInstance(
            assembly.GetType("BandKeyTray.DevicesDialog", true)!,
            api,
            list)!;
    }

    private static void Capture(Form form, string output)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));

        bitmap.Save(output);
        Console.WriteLine(output);
    }
}
