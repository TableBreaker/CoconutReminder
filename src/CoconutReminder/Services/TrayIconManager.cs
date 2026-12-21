using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WpfApplication = System.Windows.Application;

namespace CoconutReminder.Services;

public sealed class TrayIconManager : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _toggleWindowItem;
    private readonly ToolStripMenuItem _topmostItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly Icon _trayIcon;
    private readonly string _tooltipTitle;
    private long _lastDoubleClickTicks;
    private bool _disposed;

    public event Action? ToggleWindowRequested;
    public event Action? ShowWindowRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? TopmostToggled;
    public event Action<bool>? AutoStartToggled;
    public event Action? CopyApiUrlRequested;
    public event Action? OpenDataDirRequested;
    public event Action? ExitRequested;

    public TrayIconManager(int port, bool canAutoStart, string? apiHelp)
    {
        _trayIcon = LoadCoconutTrayIcon();
        _tooltipTitle = apiHelp is null ? "CoconutReminder" : $"CoconutReminder · API 未启动 (:{port})";

        var menu = new ContextMenuStrip();

        _toggleWindowItem = new ToolStripMenuItem("显示 / 隐藏窗口");
        _toggleWindowItem.Click += (_, _) => ToggleWindowRequested?.Invoke();

        var settingsItem = new ToolStripMenuItem("配置管理（标签与项目）...");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _topmostItem = new ToolStripMenuItem("窗口置顶") { CheckOnClick = false };
        _topmostItem.Click += (_, _) => TopmostToggled?.Invoke(!_topmostItem.Checked);

        _autoStartItem = new ToolStripMenuItem(canAutoStart ? "开机自启动（仅托盘）" : "开机自启动（仅默认数据目录可用）")
        {
            Enabled = canAutoStart
        };
        _autoStartItem.Click += (_, _) => AutoStartToggled?.Invoke(!_autoStartItem.Checked);

        var copyApiItem = new ToolStripMenuItem($"复制 API 地址 (:{port})") { Enabled = apiHelp is null };
        copyApiItem.Click += (_, _) => CopyApiUrlRequested?.Invoke();

        var openDataItem = new ToolStripMenuItem("打开配置目录");
        openDataItem.Click += (_, _) => OpenDataDirRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(_toggleWindowItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(_topmostItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(copyApiItem);
        if (apiHelp is not null)
        {
            var apiHelpItem = new ToolStripMenuItem("本地 API 未启动，查看解决方法…");
            apiHelpItem.Click += (_, _) => MessageBox.Show(apiHelp, "CoconutReminder · 本地 API 未启动",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            menu.Items.Add(apiHelpItem);
        }
        menu.Items.Add(openDataItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = _tooltipTitle,
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            // Ignore trailing click synthesized right after a double-click
            if (Environment.TickCount64 - _lastDoubleClickTicks < 220)
            {
                return;
            }

            ToggleWindowRequested?.Invoke();
        };

        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            _lastDoubleClickTicks = Environment.TickCount64;
            ShowWindowRequested?.Invoke();
        };
    }

    public void UpdateMenuState(bool topmost, bool autoStartEnabled, int activeCount)
    {
        if (_disposed)
        {
            return;
        }

        _topmostItem.Checked = topmost;
        _autoStartItem.Checked = autoStartEnabled;
        var tooltip = activeCount > 0
            ? $"{_tooltipTitle} · {activeCount} 进行中"
            : $"{_tooltipTitle} · 空闲";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(2600, title, message, icon);
        }
        catch
        {
            // ignore balloon errors on headless/restricted shells
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }

    private static Icon LoadCoconutTrayIcon()
    {
        try
        {
            var resourceInfo = WpfApplication.GetResourceStream(new Uri("pack://application:,,,/Assets/coconut.ico", UriKind.Absolute));
            if (resourceInfo?.Stream is not null)
            {
                using var stream = resourceInfo.Stream;
                var smallSize = SystemInformation.SmallIconSize;
                return new Icon(stream, smallSize);
            }
        }
        catch
        {
            // Fallback to programmatic icon below if resource unavailable
        }

        return CreateFallbackTrayIcon();
    }

    private static Icon CreateFallbackTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using (var bgBrush = new SolidBrush(Color.FromArgb(247, 241, 229)))
            using (var borderPen = new Pen(Color.FromArgb(210, 194, 170), 1.6f))
            {
                g.FillEllipse(bgBrush, 1.5f, 1.5f, 29f, 29f);
                g.DrawEllipse(borderPen, 1.5f, 1.5f, 29f, 29f);
            }

            using (var blue = new SolidBrush(Color.FromArgb(126, 147, 166)))
            using (var sage = new SolidBrush(Color.FromArgb(132, 155, 133)))
            using (var mauve = new SolidBrush(Color.FromArgb(164, 137, 150)))
            {
                g.FillEllipse(blue, 6f, 7f, 12f, 12f);
                g.FillEllipse(sage, 15.5f, 13.5f, 10.5f, 10.5f);
                g.FillEllipse(mauve, 7.5f, 17.5f, 7.5f, 7.5f);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
