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
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _topmostItem;
    private readonly ToolStripMenuItem _edgeAutoHideItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly ToolStripMenuItem _languageMenuItem;
    private readonly ToolStripMenuItem _langAutoItem;
    private readonly ToolStripMenuItem _langZhItem;
    private readonly ToolStripMenuItem _langEnItem;
    private readonly ToolStripMenuItem _copyApiItem;
    private readonly ToolStripMenuItem? _apiHelpItem;
    private readonly ToolStripMenuItem _openDataItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly Icon _trayIcon;
    private readonly int _port;
    private readonly bool _canAutoStart;
    private readonly Func<string>? _apiHelpProvider;
    private int _lastActiveCount;
    private long _lastDoubleClickTicks;
    private bool _disposed;

    public event Action? ToggleWindowRequested;
    public event Action? ShowWindowRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? TopmostToggled;
    public event Action<bool>? EdgeAutoHideToggled;
    public event Action<bool>? AutoStartToggled;
    public event Action<string>? LanguageSelected;
    public event Action? CopyApiUrlRequested;
    public event Action? OpenDataDirRequested;
    public event Action? ExitRequested;

    public TrayIconManager(int port, bool canAutoStart, Func<string>? apiHelpProvider)
    {
        _port = port;
        _canAutoStart = canAutoStart;
        _apiHelpProvider = apiHelpProvider;
        _trayIcon = LoadCoconutTrayIcon();

        var menu = new ContextMenuStrip();

        _toggleWindowItem = new ToolStripMenuItem();
        _toggleWindowItem.Click += (_, _) => ToggleWindowRequested?.Invoke();

        _settingsItem = new ToolStripMenuItem();
        _settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _topmostItem = new ToolStripMenuItem { CheckOnClick = false };
        _topmostItem.Click += (_, _) => TopmostToggled?.Invoke(!_topmostItem.Checked);

        _edgeAutoHideItem = new ToolStripMenuItem { CheckOnClick = false };
        _edgeAutoHideItem.Click += (_, _) => EdgeAutoHideToggled?.Invoke(!_edgeAutoHideItem.Checked);

        _autoStartItem = new ToolStripMenuItem { Enabled = canAutoStart };
        _autoStartItem.Click += (_, _) => AutoStartToggled?.Invoke(!_autoStartItem.Checked);

        _languageMenuItem = new ToolStripMenuItem();
        _langAutoItem = new ToolStripMenuItem();
        _langAutoItem.Click += (_, _) => LanguageSelected?.Invoke(AppLanguage.Auto);
        _langZhItem = new ToolStripMenuItem();
        _langZhItem.Click += (_, _) => LanguageSelected?.Invoke(AppLanguage.ZhCn);
        _langEnItem = new ToolStripMenuItem();
        _langEnItem.Click += (_, _) => LanguageSelected?.Invoke(AppLanguage.EnUs);
        _languageMenuItem.DropDownItems.Add(_langAutoItem);
        _languageMenuItem.DropDownItems.Add(_langZhItem);
        _languageMenuItem.DropDownItems.Add(_langEnItem);

        _copyApiItem = new ToolStripMenuItem { Enabled = apiHelpProvider is null };
        _copyApiItem.Click += (_, _) => CopyApiUrlRequested?.Invoke();

        _openDataItem = new ToolStripMenuItem();
        _openDataItem.Click += (_, _) => OpenDataDirRequested?.Invoke();

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(_toggleWindowItem);
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_topmostItem);
        menu.Items.Add(_edgeAutoHideItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(_languageMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_copyApiItem);
        if (apiHelpProvider is not null)
        {
            var helpProvider = apiHelpProvider;
            _apiHelpItem = new ToolStripMenuItem();
            _apiHelpItem.Click += (_, _) => MessageBox.Show(
                helpProvider(),
                L.Get("Str_Tray_ApiHelpDialogTitle"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            menu.Items.Add(_apiHelpItem);
        }
        menu.Items.Add(_openDataItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Visible = true,
            ContextMenuStrip = menu
        };

        ApplyLanguage();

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

    public void ApplyLanguage()
    {
        if (_disposed)
        {
            return;
        }

        _toggleWindowItem.Text = L.Get("Str_Tray_ToggleWindow");
        _settingsItem.Text = L.Get("Str_Tray_Settings");
        _topmostItem.Text = L.Get("Str_Tray_Topmost");
        _edgeAutoHideItem.Text = L.Get("Str_Tray_EdgeAutoHide");
        _autoStartItem.Text = _canAutoStart
            ? L.Get("Str_Tray_AutoStart")
            : L.Get("Str_Tray_AutoStartDefaultOnly");

        _languageMenuItem.Text = L.Get("Str_Tray_Language");
        _langAutoItem.Text = L.Get("Str_Settings_LangAuto");
        _langZhItem.Text = L.Get("Str_Settings_LangZh");
        _langEnItem.Text = L.Get("Str_Settings_LangEn");

        var pref = L.Preference;
        _langAutoItem.Checked = pref == AppLanguage.Auto;
        _langZhItem.Checked = pref == AppLanguage.ZhCn;
        _langEnItem.Checked = pref == AppLanguage.EnUs;

        _copyApiItem.Text = L.Format("Str_Tray_CopyApiUrl", _port);
        if (_apiHelpItem is not null)
        {
            _apiHelpItem.Text = L.Get("Str_Tray_ApiHelpItem");
        }
        _openDataItem.Text = L.Get("Str_Tray_OpenDataDir");
        _exitItem.Text = L.Get("Str_Tray_Exit");

        UpdateTooltip(_lastActiveCount);
    }

    public void UpdateMenuState(bool topmost, bool edgeAutoHide, bool autoStartEnabled, int activeCount)
    {
        if (_disposed)
        {
            return;
        }

        _topmostItem.Checked = topmost;
        _edgeAutoHideItem.Checked = edgeAutoHide;
        _autoStartItem.Checked = autoStartEnabled;
        _lastActiveCount = activeCount;
        UpdateTooltip(activeCount);
    }

    private void UpdateTooltip(int activeCount)
    {
        var title = _apiHelpProvider is null
            ? "CoconutReminder"
            : L.Format("Str_Tray_ApiNotStartedTitle", _port);
        var tooltip = activeCount > 0
            ? L.Format("Str_Tray_TooltipActive", title, activeCount)
            : L.Format("Str_Tray_TooltipIdle", title);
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
