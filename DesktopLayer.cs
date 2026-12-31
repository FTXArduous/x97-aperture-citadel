using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Woee;

internal static class DesktopLayer
{
    public static void Run(string[] args)
    {
        double? seconds = null;
        if (args.Length > 0 && double.TryParse(args[0], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            seconds = parsed;
        }

        Native.SetProcessDpiAwarenessContext(Native.DpiAwarenessPerMonitorV2);
        Application.EnableVisualStyles();

        var app = new LayerApp();
        try
        {
            app.Start(seconds);
            Application.Run(app);
        }
        finally
        {
            app.Shutdown();
        }
    }
}

internal sealed class LayerApp : ApplicationContext
{
    private readonly List<TaskbarState> _taskbars = new();
    private readonly List<BarForm> _bars = new();
    private readonly ProcessActivityTracker _activity = new();
    private readonly Dictionary<string, Bitmap> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer _trayTimer = new() { Interval = 1000 };
    private TrayAutomation? _trayAutomation;
    private ShellTiming? _timing;
    private FileVerifier? _verifier;
    private readonly System.Windows.Forms.Timer _weatherTimer = new() { Interval = 15 * 60 * 1000 };
    private readonly System.Windows.Forms.Timer _strobeTimer = new() { Interval = 1000 / 24 };
    private readonly System.Windows.Forms.Timer _blendTimer = new() { Interval = 1000 / 48 };
    private readonly System.Windows.Forms.Timer _mixTimer = new() { Interval = 1000 / 24 };
    private readonly System.Windows.Forms.Timer _bubbleTimer = new() { Interval = 1000 / 24 };
    private readonly PreviewForm _preview;
    private readonly NewDesktopTip _newDesktopTip;
    private readonly HashSet<int> _pressed = new();
    private Native.LowLevelKeyboardProc? _hookProc;
    private IntPtr _hook;
    private bool _exitRequested;
    private bool _stopped;
    private long _deadlineTick = long.MaxValue;
    private long _lastHoverTick;
    private Group? _previewGroup;
    private BarForm? _previewBar;
    private List<(string Key, string Path)> _pinned = new();

    public LayerApp()
    {
        _preview = new PreviewForm(hwnd =>
        {
            Native.ActivateWindow(hwnd);
            HidePreview();
        });
        _newDesktopTip = new NewDesktopTip();
        _refreshTimer.Tick += (_, _) => Refresh();
        _hoverTimer.Tick += (_, _) => UpdateHover();
        _trayTimer.Tick += (_, _) => ScanTray();
        _weatherTimer.Tick += async (_, _) => await RefreshWeatherAsync();
        _strobeTimer.Tick += (_, _) => RenderStrobe();
        _blendTimer.Tick += (_, _) => RenderBlend();
        _mixTimer.Tick += (_, _) => RenderMix();
        _bubbleTimer.Tick += (_, _) => RenderBubbles();
    }

    private void RenderMix()
    {
        // Strobe and blend timers already redraw the bars while they are on.
        if (!Appearance.MixEnabled || Appearance.StrobeEnabled || Appearance.BlendEnabled)
        {
            return;
        }

        foreach (var bar in _bars)
        {
            bar.Render();
        }
    }

    private void RenderBubbles()
    {
        if (Appearance.BubbleAmount <= 0 && Appearance.KarrahhtruAmount <= 0 && Appearance.FlameAmount <= 0)
        {
            return;
        }

        foreach (var bar in _bars)
        {
            bar.Render();
        }
    }

    private void RenderBlend()
    {
        if (!Appearance.BlendEnabled)
        {
            return;
        }

        foreach (var bar in _bars)
        {
            bar.Render();
        }
    }

    private void RenderStrobe()
    {
        // Blend replaces the strobe while both are on, so only one timer drives the bars.
        if (!Appearance.StrobeEnabled || Appearance.BlendEnabled)
        {
            return;
        }

        foreach (var bar in _bars)
        {
            bar.Render();
        }
    }

    public void Start(double? seconds)
    {
        foreach (var taskbar in TaskbarState.HideAll())
        {
            _taskbars.Add(taskbar);
        }

        foreach (var screen in Screen.AllScreens)
        {
            var bar = new BarForm(this, screen);
            bar.Show();
            bar.RegisterAppBar();
            _bars.Add(bar);
        }

        _trayAutomation = new TrayAutomation();
        ScanTray();

        _timing = new ShellTiming();
        _timing.Start();

        _verifier = new FileVerifier(FileVerifier.DefaultRoots(), FileVerifier.DefaultRecordPath);
        _verifier.Start();

        foreach (var bar in _bars)
        {
            var search = new SearchBox(bar);
            bar.SearchField = search;
            bar.Render();
            search.Show();
        }

        _pinned = PinnedShortcuts.Load();

        _hookProc = KeyboardHook;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _hookProc, Native.GetModuleHandle(null), 0);

        if (seconds is double s)
        {
            _deadlineTick = Environment.TickCount64 + (long)(s * 1000);
        }

        Refresh();
        _refreshTimer.Start();
        _hoverTimer.Start();
        _trayTimer.Start();
        _weatherTimer.Start();
        _strobeTimer.Start();
        _blendTimer.Start();
        _mixTimer.Start();
        _bubbleTimer.Start();
        _ = RefreshWeatherAsync();
    }

    private void ScanTray()
    {
        if (_trayAutomation == null)
        {
            return;
        }

        foreach (var taskbar in _taskbars.Where(t => t.Tray != IntPtr.Zero))
        {
            var screen = Screen.FromRectangle(taskbar.TrayRect);
            var bar = _bars.FirstOrDefault(b => b.Screen.DeviceName == screen.DeviceName);
            if (bar == null)
            {
                continue;
            }

            try
            {
                var items = _trayAutomation.Scan(taskbar.Tray)
                    .Where(i => i.ClassName.StartsWith("SystemTray.", StringComparison.Ordinal)
                                && !i.Offscreen
                                && !i.Name.StartsWith("Clock", StringComparison.Ordinal))
                    .ToList();
                bar.SetTrayItems(items);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                bar.SetTrayItems(new List<TrayItem>());
            }
        }
    }

    public void InvokeTray(TrayItem item)
    {
        _trayAutomation?.Invoke(item);
    }

    private async Task RefreshWeatherAsync()
    {
        string text = await WeatherService.GetTextAsync();
        if (_stopped)
        {
            return;
        }

        foreach (var bar in _bars)
        {
            bar.WeatherText = text;
            bar.Render();
        }
    }

    public void CycleGroup(Group group)
    {
        if (group.Items.Count == 0)
        {
            if (group.LaunchPath != null)
            {
                Process.Start(new ProcessStartInfo(group.LaunchPath) { UseShellExecute = true });
            }

            return;
        }

        var foreground = Native.GetForegroundWindow();
        int index = group.Items.FindIndex(i => i.Hwnd == foreground);
        Native.ActivateWindow(group.Items[(index + 1) % group.Items.Count].Hwnd);
    }

    protected override void ExitThreadCore()
    {
        Shutdown();
        base.ExitThreadCore();
    }

    public void Shutdown()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        _refreshTimer.Stop();
        _hoverTimer.Stop();
        _trayTimer.Stop();
        _weatherTimer.Stop();
        _strobeTimer.Stop();
        _blendTimer.Stop();
        _mixTimer.Stop();
        _bubbleTimer.Stop();
        _timing?.Dispose();
        _timing = null;
        _verifier?.Dispose();
        _verifier = null;
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        _preview.Close();
        _newDesktopTip.Close();
        foreach (var bar in _bars)
        {
            bar.SearchField?.Close();
            bar.UnregisterAppBar();
            bar.Close();
        }

        foreach (var taskbar in _taskbars)
        {
            Native.SetWindowRgn(taskbar.Tray, IntPtr.Zero, true);
            Native.ShowWindow(taskbar.Tray, Native.SW_SHOW);
        }

        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }

        _icons.Clear();
    }

    private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = (int)wParam;
            int vk = Marshal.ReadInt32(lParam);
            if (message == Native.WM_KEYDOWN || message == Native.WM_SYSKEYDOWN)
            {
                _pressed.Add(vk);
                bool ctrl = _pressed.Contains(Native.VK_CONTROL) || _pressed.Contains(Native.VK_LCONTROL) || _pressed.Contains(Native.VK_RCONTROL);
                if (ctrl && _pressed.Contains(Native.VK_L) && _pressed.Contains(Native.VK_K))
                {
                    _exitRequested = true;
                    return (IntPtr)1;
                }
            }
            else if (message == Native.WM_KEYUP || message == Native.WM_SYSKEYUP)
            {
                _pressed.Remove(vk);
            }
        }

        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void Refresh()
    {
        if (_stopped)
        {
            return;
        }

        foreach (var bar in _bars)
        {
            bar.SetGroups(CollectGroups(bar), Native.GetForegroundWindow());
        }

        var watched = new HashSet<int>();
        foreach (var bar in _bars)
        {
            foreach (var item in bar.Groups.SelectMany(g => g.Items))
            {
                Native.GetWindowThreadProcessId(item.Hwnd, out uint pid);
                watched.Add((int)pid);
            }
        }

        _activity.Update(watched);
        foreach (var bar in _bars)
        {
            bar.SetStatusActivity(_activity.RecentChild(bar.StatusPid));
            bar.Render();
        }

        if (_previewBar != null && _previewGroup != null)
        {
            var group = _previewBar.Groups.FirstOrDefault(g => g.Key == _previewGroup.Key);
            if (group == null || group.Items.Count == 0)
            {
                HidePreview();
            }
            else
            {
                _previewGroup = group;
                ShowPreview(_previewBar, group);
            }
        }

    }

    public void ToggleNotifications(BarForm bar)
    {
        bar.NotifyExpanded = !bar.NotifyExpanded;
        bar.Render();
    }

    private void UpdateHover()
    {
        if (_exitRequested || Environment.TickCount64 >= _deadlineTick)
        {
            ExitThread();
            return;
        }

        var cursor = Cursor.Position;
        long now = Environment.TickCount64;

        var newDesktopBar = _bars.FirstOrDefault(b => b.NewDesktopScreenRect.Contains(cursor));
        if (newDesktopBar != null)
        {
            if (!_newDesktopTip.Visible)
            {
                _newDesktopTip.ShowAbove(newDesktopBar.NewDesktopScreenRect, newDesktopBar.UiScale);
            }
        }
        else
        {
            _newDesktopTip.HideTip();
        }

        if (_preview.Visible && _preview.Bounds.Contains(cursor))
        {
            _lastHoverTick = now;
            return;
        }

        var hoverBar = _bars.FirstOrDefault(b => b.BarBounds.Contains(cursor));
        var hover = hoverBar?.GroupAt(cursor);
        foreach (var bar in _bars)
        {
            bar.SetHover(bar == hoverBar ? hover : null);
        }

        if (hoverBar != null && hover != null)
        {
            _lastHoverTick = now;
            if (hover.Items.Count > 0 && (_previewBar != hoverBar || _previewGroup?.Key != hover.Key))
            {
                ShowPreview(hoverBar, hover);
            }
        }
        else if (_preview.Visible && now - _lastHoverTick > 350)
        {
            HidePreview();
        }
    }

    private void ShowPreview(BarForm bar, Group group)
    {
        _previewBar = bar;
        _previewGroup = group;
        _preview.ShowFor(group.Items, bar.ScreenRectOf(group), bar.Screen.Bounds, bar.UiScale);
    }

    private void HidePreview()
    {
        _preview.HideLayer();
        _previewBar = null;
        _previewGroup = null;
    }

    private List<Group> CollectGroups(BarForm bar)
    {
        var byKey = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, path) in _pinned)
        {
            byKey[key] = new Group(key) { LaunchPath = path };
        }

        foreach (var window in Native.EnumerateAppWindows())
        {
            if (!bar.Screen.Bounds.Contains(window.Center))
            {
                continue;
            }

            if (!byKey.TryGetValue(window.ProcName, out var group))
            {
                group = new Group(window.ProcName);
                byKey[window.ProcName] = group;
            }

            group.Items.Add(window);
        }

        bar.OrderKeys.RemoveAll(k => !byKey.ContainsKey(k));
        foreach (var key in byKey.Keys)
        {
            if (!bar.OrderKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                bar.OrderKeys.Add(key);
            }
        }

        var result = new List<Group>();
        foreach (var key in bar.OrderKeys)
        {
            var group = byKey[key];
            group.Icon = IconFor(group);
            result.Add(group);
        }

        return result;
    }

    private Bitmap? IconFor(Group group)
    {
        if (_icons.TryGetValue(group.Key, out var cached))
        {
            return cached;
        }

        Bitmap? bitmap = null;
        if (group.Items.Count > 0)
        {
            var handle = Native.WindowIcon(group.Items[0].Hwnd);
            if (handle != IntPtr.Zero)
            {
                using var icon = Icon.FromHandle(handle);
                bitmap = icon.ToBitmap();
            }
        }
        else if (group.LaunchPath != null)
        {
            using var icon = Icon.ExtractAssociatedIcon(group.LaunchPath);
            bitmap = icon?.ToBitmap();
        }

        if (bitmap != null)
        {
            _icons[group.Key] = bitmap;
        }

        return bitmap;
    }
}

internal sealed class TaskbarState
{
    public IntPtr Tray { get; init; }
    public Rectangle TrayRect { get; init; }

    public static List<TaskbarState> HideAll()
    {
        var trays = new List<IntPtr> { Native.FindWindow("Shell_TrayWnd", null) };
        IntPtr secondary = IntPtr.Zero;
        while ((secondary = Native.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            trays.Add(secondary);
        }

        var states = new List<TaskbarState>();
        foreach (var tray in trays.Where(t => t != IntPtr.Zero))
        {
            Native.GetWindowRect(tray, out var trayNative);
            states.Add(new TaskbarState { Tray = tray, TrayRect = trayNative.ToRectangle() });
            // An empty region keeps the taskbar visible (so UI Automation still exposes its tree) but draws nothing.
            Native.SetWindowRgn(tray, Native.CreateRectRgn(0, 0, 0, 0), true);
        }

        return states;
    }
}

internal sealed record WindowRecord(IntPtr Hwnd, string Title, string ProcName, Point Center);

internal sealed class Group
{
    public Group(string key) => Key = key;
    public string Key { get; }
    public List<WindowRecord> Items { get; } = new();
    public Bitmap? Icon { get; set; }
    public string? LaunchPath { get; init; }
}

internal static class PinnedShortcuts
{
    // Reads the same .lnk files the Windows taskbar shows as pinned, keyed by the process name they launch.
    public static List<(string Key, string Path)> Load()
    {
        var result = new List<(string Key, string Path)>();
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (!Directory.Exists(dir) || shellType == null)
        {
            return result;
        }

        dynamic shell = Activator.CreateInstance(shellType)!;
        foreach (var file in Directory.EnumerateFiles(dir, "*.lnk").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            dynamic link = shell.CreateShortcut(file);
            string target = (string)link.TargetPath;
            string exe = target;
            if (string.IsNullOrWhiteSpace(exe))
            {
                // Shortcuts such as File Explorer have no target; their icon location names the executable.
                string icon = (string)link.IconLocation;
                int comma = icon.LastIndexOf(',');
                exe = Environment.ExpandEnvironmentVariables(comma >= 0 ? icon[..comma] : icon);
            }

            string key = Path.GetFileNameWithoutExtension(exe);
            if (key.Length > 0 && !result.Any(r => r.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add((key, file));
            }
        }

        return result;
    }
}

internal sealed class BarForm : Form
{
    private const int BaseHeight = 50;

    private readonly Font _badgeFont;
    private readonly List<(Rectangle Rect, Group Group)> _groupRects = new();
    private Rectangle _startRect;
    private Rectangle _searchRect;
    private Rectangle _newDesktopRect;
    private Rectangle _notifyRect;
    private Rectangle _notifyArrowRect;
    private WindowRecord? _statusWindow;
    private Bitmap? _statusIcon;
    private string? _statusActivity;
    private Rectangle _weatherRect;
    private List<TrayItem> _trayItems = new();
    private readonly List<(Rectangle Rect, TrayItem Item)> _trayTiles = new();
    private bool _appBarRegistered;
    private Rectangle _clockRect;
    private Rectangle _settingsRect;
    private Rectangle _trayRect;

    public BarForm(LayerApp app, Screen screen)
    {
        App = app;
        Screen = screen;
        UiScale = ScreenScale(screen);
        int height = Math.Max(1, (int)Math.Round(BaseHeight * UiScale));
        BarBounds = new Rectangle(screen.Bounds.X, screen.Bounds.Bottom - height, screen.Bounds.Width, height);
        _badgeFont = new Font(Theme.BadgeFamily, 9f * UiScale, FontStyle.Bold, GraphicsUnit.Point);

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.Black;
        Bounds = BarBounds;
        Appearance.Changed += OnAppearanceChanged;
    }

    public LayerApp App { get; }
    public Screen Screen { get; }
    public float UiScale { get; }
    public Rectangle BarBounds { get; }
    public List<string> OrderKeys { get; } = new();
    public List<Group> Groups { get; private set; } = new();
    public Group? HoverGroup { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string WeatherText { get; set; } = "Loading weather...";
    public IntPtr ActiveWindow { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public SearchBox? SearchField { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool NotifyExpanded { get; set; } = true;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW;
            cp.ExStyle &= ~Native.WS_EX_APPWINDOW;
            return cp;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnPaint(PaintEventArgs e)
    {
    }

    public int S(double value) => (int)Math.Round(value * UiScale);

    public void RegisterAppBar()
    {
        var data = new Native.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = Handle,
            uCallbackMessage = Native.WM_APPBAR,
        };
        Native.SHAppBarMessage(Native.ABM_NEW, ref data);
        data.uEdge = Native.ABE_BOTTOM;
        data.rc = new Native.NativeRect(BarBounds);
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref data);
        _appBarRegistered = true;
    }

    public void UnregisterAppBar()
    {
        if (!_appBarRegistered)
        {
            return;
        }

        var data = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = Handle };
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref data);
        _appBarRegistered = false;
    }

    public void SetTrayItems(List<TrayItem> items)
    {
        _trayItems = items;
        Render();
    }

    public void SetGroups(List<Group> groups, IntPtr activeWindow)
    {
        Groups = groups;
        ActiveWindow = activeWindow;

        // Follow the foreground app; keep the last one when the desktop or a non-bar window is focused.
        foreach (var group in groups)
        {
            var window = group.Items.FirstOrDefault(w => w.Hwnd == activeWindow);
            if (window != null)
            {
                _statusWindow = window;
                _statusIcon = group.Icon;
                Native.GetWindowThreadProcessId(window.Hwnd, out uint pid);
                StatusPid = (int)pid;
                break;
            }
        }
    }

    public int StatusPid { get; private set; }

    public void SetStatusActivity(string? activity)
    {
        _statusActivity = activity;
    }

    public void SetHover(Group? group)
    {
        if (HoverGroup?.Key == group?.Key)
        {
            return;
        }

        HoverGroup = group;
        Render();
    }

    public Group? GroupAt(Point screenPoint)
    {
        var client = new Point(screenPoint.X - BarBounds.X, screenPoint.Y - BarBounds.Y);
        return _groupRects.FirstOrDefault(r => r.Rect.Contains(client)).Group;
    }

    public Rectangle ScreenRectOf(Group group)
    {
        var entry = _groupRects.FirstOrDefault(r => r.Group.Key == group.Key);
        return new Rectangle(BarBounds.X + entry.Rect.X, BarBounds.Y, entry.Rect.Width, entry.Rect.Height);
    }

    public Rectangle NewDesktopScreenRect =>
        new(BarBounds.X + _newDesktopRect.X, BarBounds.Y + _newDesktopRect.Y, _newDesktopRect.Width, _newDesktopRect.Height);

    public void Render()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        LayoutItems();
        int width = BarBounds.Width;
        int height = BarBounds.Height;

        using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb))
        {
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);
                Flame.Draw(g, width, height, Appearance.FlameAmount);
                DrawBackground(g, width, height);
                DrawEdgeStrips(g, width, height);
                DrawBubbles(g, width, height);
                DrawKarrahhtru(g, width, height);
                Lasers.Draw(g, width, height, Appearance.LaserAmount, Appearance.LaserStyle, Appearance.EnabledLaserColors());
                DrawWeather(g);
                DrawNotifications(g);
                DrawStart(g);
                DrawNewDesktop(g);
                DrawGroups(g);
                DrawTray(g);
                DrawClock(g);
                DrawSettingsGlyph(g);
            }

            Native.PresentBitmap(Handle, bitmap, BarBounds.Location, BarBounds.Size);
        }

        if (SearchField != null)
        {
            SearchField.Bounds = new Rectangle(BarBounds.X + _searchRect.X, BarBounds.Y + _searchRect.Y, _searchRect.Width, _searchRect.Height);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (_startRect.Contains(e.Location))
        {
            Native.PressStartKey();
            return;
        }

        if (_notifyArrowRect.Contains(e.Location))
        {
            App.ToggleNotifications(this);
            return;
        }

        if (NotifyExpanded && _notifyRect.Contains(e.Location) && _statusWindow != null)
        {
            Native.ActivateWindow(_statusWindow.Hwnd);
            return;
        }

        if (_newDesktopRect.Contains(e.Location))
        {
            Native.PressNewDesktop();
            return;
        }

        if (_settingsRect.Contains(e.Location))
        {
            AppearanceForm.ShowSettings();
            return;
        }

        var tile = _trayTiles.FirstOrDefault(t => t.Rect.Contains(e.Location));
        if (tile.Item != null)
        {
            App.InvokeTray(tile.Item);
            return;
        }

        var group = _groupRects.FirstOrDefault(r => r.Rect.Contains(e.Location)).Group;
        if (group != null)
        {
            App.CycleGroup(group);
        }
    }

    private void LayoutItems()
    {
        int height = BarBounds.Height;
        int pad = S(6);
        int startX = BarBounds.Width * 3 / 14;
        int openRight = startX - pad;

        // The status panel keeps its right edge and arrow, and grows 25% to the left. The weather widget gives up the room.
        int baseOpenLeft = pad + Math.Min(S(170), BarBounds.Width / 6) + pad;
        int basePanelWidth = (openRight - baseOpenLeft) * 4 / 5;
        int panelRight = baseOpenLeft + basePanelWidth;
        int panelWidth = basePanelWidth * 5 / 4;
        int panelLeft = panelRight - panelWidth;
        _weatherRect = new Rectangle(pad, S(9), Math.Max(S(60), panelLeft - pad - pad), height - S(18));
        _startRect = new Rectangle(startX, 0, height, height);
        int searchWidth = Math.Min(S(260), BarBounds.Width / 4);
        _searchRect = new Rectangle(_startRect.Right + pad, S(9), searchWidth, height - S(18));
        _newDesktopRect = new Rectangle(_searchRect.Right + pad, 0, height, height);

        _notifyRect = new Rectangle(panelLeft, S(6), panelWidth, height - S(12));
        _notifyArrowRect = new Rectangle(_notifyRect.Right, S(6), openRight - _notifyRect.Right, height - S(12));

        int tileWidth = S(26);
        int trayWidth = _trayItems.Count * tileWidth;
        _clockRect = new Rectangle(BarBounds.Width - S(84), 0, S(84), height);
        _settingsRect = new Rectangle(_clockRect.X - S(30), 0, S(30), height);
        _trayRect = new Rectangle(_settingsRect.X - S(4) - trayWidth, 0, trayWidth, height);
        _trayTiles.Clear();
        for (int i = 0; i < _trayItems.Count; i++)
        {
            _trayTiles.Add((new Rectangle(_trayRect.X + i * tileWidth, 0, tileWidth, height), _trayItems[i]));
        }

        int groupRight = _trayRect.X - S(8);
        int x = _newDesktopRect.Right + S(8);
        _groupRects.Clear();
        foreach (var group in Groups)
        {
            if (x + height > groupRight)
            {
                break;
            }

            _groupRects.Add((new Rectangle(x, 0, height, height), group));
            x += height + S(2);
        }
    }

    private static void DrawBackground(Graphics g, int width, int height)
    {
        var rect = new Rectangle(0, 0, width, height);
        // Mostly transparent by default so the wallpaper shows through the whole bar; the strobe drives it when on.
        int alpha = Appearance.BlendEnabled ? ClockBlend.Alpha() : Appearance.StrobeEnabled ? ClockStrobe.BackgroundAlpha() : Appearance.Opacity;
        Color main = Appearance.MainColor;
        Color light = Shift(main, 44);
        Color dark = Shift(main, -24);
        var mode = Appearance.Direction == GradientDirection.Vertical ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal;

        // Layers: the base is the 14-color mix, else the main-color gradient (if on). Metal plates sit on top at the same alpha.
        bool baseDrawn = false;
        if (Appearance.MixEnabled)
        {
            ColorMix.Draw(g, rect, alpha, Appearance.MixDivision);
            baseDrawn = true;
        }
        else if (Appearance.MainColorEnabled)
        {
            using var gradient = new LinearGradientBrush(rect, Color.Black, Color.Black, mode);
            gradient.InterpolationColors = new ColorBlend
            {
                Positions = new[] { 0f, 0.5f, 1f },
                Colors = new[]
                {
                    Color.FromArgb(alpha, light),
                    Color.FromArgb(alpha, main),
                    Color.FromArgb(alpha, dark),
                },
            };
            g.FillRectangle(gradient, rect);
            baseDrawn = true;
        }

        if (Appearance.MetalEnabled && Appearance.GlassEnabled)
        {
            MetalTexture.DrawGlass(g, rect, alpha, Appearance.GlassSeed, fillBase: !baseDrawn);
        }
        else if (Appearance.MetalEnabled)
        {
            MetalTexture.Draw(g, rect, alpha, Appearance.MetalStyle, fillBase: !baseDrawn);
        }


        using (var sheen = new LinearGradientBrush(rect, Color.FromArgb(28, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
        {
            g.FillRectangle(sheen, rect);
        }

    }

    private static void DrawEdgeStrips(Graphics g, int width, int height)
    {
        Color accent = Appearance.MainColor;
        g.DrawImageUnscaled(EdgeStripBitmap(width, accent, outerIsTop: true), 0, 0);
        g.DrawImageUnscaled(EdgeStripBitmap(width, accent, outerIsTop: false), 0, height - EdgeStripHeight);
    }

    // Bubbles rise along seeded lanes. Each uses the edge strip's palette: the accent on the rim,
    // and a gray-to-accent horizontal blend in the core, at the same 21% alpha as the edge strips.
    private static void DrawBubbles(Graphics g, int width, int height)
    {
        int amount = Appearance.BubbleAmount;
        if (amount <= 0 || width <= 0)
        {
            return;
        }

        Color accent = Appearance.MainColor;
        var gray = Color.FromArgb(128, 128, 128);
        double seconds = Environment.TickCount64 / 1000.0;
        int count = Math.Max(1, amount * 60 / 100);
        for (int i = 0; i < count; i++)
        {
            var random = new Random(i * 7919 + 101);
            double lane = random.NextDouble();
            double radius = 1.5 + random.NextDouble() * 2.5;
            double speed = 8 + random.NextDouble() * 14;
            double phase = random.NextDouble();
            double wobble = random.NextDouble() * Math.PI * 2;

            double travel = height + radius * 4;
            double rise = (seconds * speed / travel + phase) % 1.0;
            double y = height + radius * 2 - rise * travel;
            double x = lane * width + Math.Sin(seconds * 0.7 + wobble) * 2.0;

            double horizontal = Math.Clamp(x / width, 0, 1);
            Color core = horizontal < 0.5
                ? Blend(gray, accent, horizontal * 2)
                : Blend(accent, gray, (horizontal - 0.5) * 2);

            using var rim = new SolidBrush(Color.FromArgb(EdgeStripAlpha, accent));
            g.FillEllipse(rim, (float)(x - radius), (float)(y - radius), (float)(radius * 2), (float)(radius * 2));
            double inner = radius * 0.55;
            using var center = new SolidBrush(Color.FromArgb(EdgeStripAlpha, core));
            g.FillEllipse(center, (float)(x - inner), (float)(y - inner), (float)(inner * 2), (float)(inner * 2));
        }
    }

    private const int EdgeStripHeight = 3;
    private const int EdgeStripAlpha = 54; // about 21% opacity
    private static readonly Dictionary<string, Bitmap> EdgeStripCache = new();
    private static readonly Dictionary<string, Bitmap> KarrahhtruCache = new();

    private static void DrawKarrahhtru(Graphics g, int width, int height)
    {
        if (Appearance.KarrahhtruAmount <= 0 || width <= 0 || height <= 0)
        {
            return;
        }

        g.DrawImageUnscaled(KarrahhtruBitmap(width, height, Appearance.KarrahhtruAmount), 0, 0);
    }

    // Neutral overlay, cached by size and strength. One horizontal pipe runs the full width of the bar (highlight
    // near the top third, shadow toward the bottom), a 45 degree sheen runs down and to the right, and the corners
    // are darkened so the bar reads as rounded.
    private static Bitmap KarrahhtruBitmap(int width, int height, int amount)
    {
        string key = $"{width}|{height}|{amount}";
        if (KarrahhtruCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (KarrahhtruCache.Count > 8)
        {
            foreach (var old in KarrahhtruCache.Values)
            {
                old.Dispose();
            }

            KarrahhtruCache.Clear();
        }

        double strength = amount / 100.0;
        double radius = height * 0.5;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        for (int y = 0; y < height; y++)
        {
            double v = y / (double)Math.Max(1, height - 1);
            double pipe = Math.Cos(2 * Math.PI * (v - 0.3));
            for (int x = 0; x < width; x++)
            {
                double diagonal = (x - y + height) / (double)(width + height);
                double sheen = Math.Exp(-Math.Pow(diagonal - 0.35, 2) / 0.006);
                double shade = 0.5 * pipe + 0.8 * sheen;

                double dx = Math.Max(0, Math.Max(radius - x, x - (width - 1 - radius)));
                double dy = Math.Max(0, Math.Max(radius - y, y - (height - 1 - radius)));
                double corner = dx > 0 && dy > 0
                    ? Math.Clamp(Math.Sqrt(dx * dx + dy * dy) - radius + 1, 0, 1)
                    : 0;

                double lightAlpha = Math.Max(0, shade) * strength * 70;
                double darkAlpha = Math.Max(-shade * strength * 70, corner * strength * 90);
                Color pixel = lightAlpha >= darkAlpha
                    ? Color.FromArgb((int)Math.Clamp(lightAlpha, 0, 255), 255, 255, 255)
                    : Color.FromArgb((int)Math.Clamp(darkAlpha, 0, 255), 40, 40, 40);
                bitmap.SetPixel(x, y, pixel);
            }
        }

        KarrahhtruCache[key] = bitmap;
        return bitmap;
    }

    // 3 px strip: each pixel blends the horizontal layer (gray, chosen color, gray)
    // with the vertical layer (chosen color on the outer edge fading to gray inward), at a constant alpha.
    private static Bitmap EdgeStripBitmap(int width, Color accent, bool outerIsTop)
    {
        string key = $"{width}|{accent.ToArgb()}|{outerIsTop}";
        if (EdgeStripCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (EdgeStripCache.Count > 8)
        {
            foreach (var old in EdgeStripCache.Values)
            {
                old.Dispose();
            }

            EdgeStripCache.Clear();
        }

        var gray = Color.FromArgb(128, 128, 128);
        var bitmap = new Bitmap(Math.Max(1, width), EdgeStripHeight, PixelFormat.Format32bppArgb);
        for (int x = 0; x < bitmap.Width; x++)
        {
            double t = bitmap.Width == 1 ? 0 : x / (double)(bitmap.Width - 1);
            Color horizontal = t < 0.5
                ? Blend(gray, accent, t * 2)
                : Blend(accent, gray, (t - 0.5) * 2);

            for (int y = 0; y < EdgeStripHeight; y++)
            {
                int fromOuter = outerIsTop ? y : EdgeStripHeight - 1 - y;
                Color vertical = Blend(accent, gray, fromOuter / (double)(EdgeStripHeight - 1));
                bitmap.SetPixel(x, y, Color.FromArgb(EdgeStripAlpha, Blend(horizontal, vertical, 0.5)));
            }
        }

        EdgeStripCache[key] = bitmap;
        return bitmap;
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        int Mix(int a, int b) => (int)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    private void DrawWeather(Graphics g)
    {
        using var font = new Font("Segoe UI", 9f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(225, 225, 225));
        var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        g.DrawString(WeatherText, font, brush, _weatherRect, format);
    }

    private void DrawStart(Graphics g)
    {
        int size = Math.Max(2, (int)(_startRect.Height * 0.31));
        int gap = Math.Max(1, (int)(_startRect.Height * 0.03));
        int total = size * 2 + gap;
        int x0 = _startRect.X + (_startRect.Width - total) / 2;
        int y0 = _startRect.Y + S(6);
        var glyph = new Rectangle(x0, y0, total, total);
        using (var brush = new LinearGradientBrush(glyph, Color.FromArgb(240, 225, 225, 225), Color.FromArgb(240, 40, 40, 44), LinearGradientMode.Vertical))
        {
            g.FillRectangle(brush, x0, y0, size, size);
            g.FillRectangle(brush, x0 + size + gap, y0, size, size);
            g.FillRectangle(brush, x0, y0 + size + gap, size, size);
            g.FillRectangle(brush, x0 + size + gap, y0 + size + gap, size, size);
        }

        DrawStartLabel(g, glyph);
    }

    private void DrawNewDesktop(Graphics g)
    {
        int s = S(10);
        int cx = _newDesktopRect.X + _newDesktopRect.Width / 2;
        int cy = _newDesktopRect.Y + _newDesktopRect.Height / 2;
        var back = new Rectangle(cx - s / 2 + S(2), cy - s / 2 - S(2), s, s);
        var front = new Rectangle(cx - s / 2 - S(2), cy - s / 2 + S(2), s, s);
        using var pen = new Pen(Color.FromArgb(230, 225, 225, 225), Math.Max(1, S(1)));
        using var fill = new SolidBrush(Color.FromArgb(200, 40, 40, 44));
        g.DrawRectangle(pen, back);
        g.FillRectangle(fill, front);
        g.DrawRectangle(pen, front);
        g.DrawLine(pen, front.X + front.Width / 2, front.Y + S(2), front.X + front.Width / 2, front.Y + front.Height - S(2));
        g.DrawLine(pen, front.X + S(2), front.Y + front.Height / 2, front.X + front.Width - S(2), front.Y + front.Height / 2);
    }

    private void DrawTray(Graphics g)
    {
        if (_trayTiles.Count == 0)
        {
            return;
        }

        using var font = new Font("Segoe MDL2 Assets", 10f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        foreach (var (rect, item) in _trayTiles)
        {
            if (item.Name.StartsWith("Power", StringComparison.OrdinalIgnoreCase))
            {
                DrawBattery(g, rect);
                continue;
            }
            g.DrawString(TrayGlyph(item), font, brush, rect, format);
        }
    }

    private static string TrayGlyph(TrayItem item)
    {
        string name = item.Name;
        if (name.StartsWith("Show Hidden", StringComparison.OrdinalIgnoreCase)) return "\uE70D";
        if (name.StartsWith("Privacy", StringComparison.OrdinalIgnoreCase)) return "\uE720";
        if (name.StartsWith("Network", StringComparison.OrdinalIgnoreCase)) return name.Contains("wired", StringComparison.OrdinalIgnoreCase) ? "\uE839" : "\uE701";
        if (name.StartsWith("Volume", StringComparison.OrdinalIgnoreCase)) return "\uE767";
        return name.Length > 0 ? name[..1] : "?";
    }

    // Reads the live charge level and AC state from the documented GetSystemPowerStatus API.
    private void DrawBattery(Graphics g, Rectangle tile)
    {
        bool known = Native.GetSystemPowerStatus(out var status);
        bool hasBattery = known && status.BatteryFlag != 128 && status.BatteryFlag != 255;
        int percent = hasBattery && status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : 0;
        bool pluggedIn = known && status.ACLineStatus == 1;

        int bodyW = S(20);
        int bodyH = S(11);
        int nubW = S(2);
        int nubH = S(5);
        int x = tile.X + (tile.Width - (bodyW + nubW)) / 2;
        int y = tile.Y + (tile.Height - bodyH) / 2;
        var body = new Rectangle(x, y, bodyW, bodyH);
        var nub = new Rectangle(body.Right, y + (bodyH - nubH) / 2, nubW, nubH);

        Color light = Color.FromArgb(230, 230, 230);
        Color low = Color.FromArgb(255, 99, 71);
        Color plug = Color.FromArgb(255, 200, 60);
        using var pen = new Pen(light, 1f);
        using var lightBrush = new SolidBrush(light);
        using var fillBrush = new SolidBrush(!pluggedIn && percent <= 20 ? low : light);

        g.DrawRectangle(pen, body);
        g.FillRectangle(lightBrush, nub);

        int pad = S(2);
        int innerW = body.Width - pad * 2;
        int fillW = innerW * percent / 100;
        if (fillW > 0)
        {
            g.FillRectangle(fillBrush, new Rectangle(body.X + pad, body.Y + pad, fillW, body.Height - pad * 2));
        }

        if (pluggedIn)
        {
            // Lightning-bolt plug mark drawn over the battery body when on AC power.
            float h = bodyH - S(3);
            float w = bodyH * 0.55f;
            float left = body.X + (body.Width - w) / 2f;
            float top = body.Y + S(1.5f);
            var bolt = new PointF[]
            {
                new(left + w * 0.6f, top),
                new(left, top + h * 0.55f),
                new(left + w * 0.5f, top + h * 0.55f),
                new(left + w * 0.4f, top + h),
                new(left + w, top + h * 0.4f),
                new(left + w * 0.5f, top + h * 0.4f),
            };
            using var boltBrush = new SolidBrush(plug);
            g.FillPolygon(boltBrush, bolt);
        }
    }

    private void DrawClock(Graphics g)
    {
        var now = DateTime.Now;
        using var timeFont = new Font("Segoe UI", 9f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var dateFont = new Font("Segoe UI", 7.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
        string timeText = now.ToString("h:mm tt");
        string dateText = now.ToString("M/d/yyyy");
        SizeF timeSize = g.MeasureString(timeText, timeFont, _clockRect.Width, format);
        SizeF dateSize = g.MeasureString(dateText, dateFont, _clockRect.Width, format);
        // Stack the two lines back to back and center the block vertically in the clock area.
        float top = _clockRect.Y + (_clockRect.Height - (timeSize.Height + dateSize.Height)) / 2f;
        g.DrawString(timeText, timeFont, brush, new RectangleF(_clockRect.X, top, _clockRect.Width, timeSize.Height), format);
        g.DrawString(dateText, dateFont, brush, new RectangleF(_clockRect.X, top + timeSize.Height, _clockRect.Width, dateSize.Height), format);

        if (Appearance.BlendEnabled || Appearance.StrobeEnabled)
        {
            float blockWidth = Math.Max(timeSize.Width, dateSize.Width);
            float blockLeft = _clockRect.X + (_clockRect.Width - blockWidth) / 2f;
            float blockBottom = top + timeSize.Height + dateSize.Height;
            var blinkRect = new Rectangle((int)blockLeft - S(12), (int)blockBottom - S(3), S(10), S(3));
            if (Appearance.BlendEnabled)
            {
                ClockBlend.Draw(g, blinkRect);
            }
            else
            {
                ClockStrobe.Draw(g, blinkRect);
            }
        }
    }

    private void DrawSettingsGlyph(Graphics g)
    {
        // Segoe MDL2 Assets U+E713 is the Settings gear on Windows 10 and 11.
        using var font = new Font("Segoe MDL2 Assets", 10f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(225, 225, 225));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("\uE713", font, brush, _settingsRect, format);
    }

    private void OnAppearanceChanged()
    {
        if (IsHandleCreated)
        {
            Render();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Appearance.Changed -= OnAppearanceChanged;
        base.OnFormClosed(e);
    }

    private static Color Shift(Color c, int amount)
    {
        return Color.FromArgb(c.A,
            Math.Clamp(c.R + amount, 0, 255),
            Math.Clamp(c.G + amount, 0, 255),
            Math.Clamp(c.B + amount, 0, 255));
    }

    private void DrawStartLabel(Graphics g, Rectangle glyph)
    {
        using var family = new FontFamily(Theme.BadgeFamily);
        using var path = new GraphicsPath();
        path.AddString("Atrium Copia", family, (int)FontStyle.Bold, 3f * UiScale, Point.Empty, StringFormat.GenericDefault);
        var bounds = path.GetBounds();
        float dx = glyph.X + glyph.Width / 2f - (bounds.X + bounds.Width / 2f);
        float dy = glyph.Bottom + S(1) - bounds.Y;
        using var matrix = new Matrix();
        matrix.Translate(dx, dy);
        path.Transform(matrix);
        using var outline = new Pen(Color.Black, Math.Max(1f, UiScale * 0.6f)) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Color.FromArgb(230, 255, 32, 48));
        g.DrawPath(outline, path);
        g.FillPath(fill, path);
    }

    private void DrawNotifications(Graphics g)
    {
        if (NotifyExpanded && _statusWindow != null)
        {
            using var panelPath = RoundedPath(_notifyRect, S(6));
            using var fill = new SolidBrush(Color.FromArgb(215, 34, 34, 34));
            using var border = new Pen(Color.FromArgb(110, 110, 110), 1f);
            g.FillPath(fill, panelPath);
            g.DrawPath(border, panelPath);
            DrawStatusCard(g);
        }

        DrawNotifyArrow(g);
    }

    private void DrawStatusCard(Graphics g)
    {
        var state = g.Save();
        g.SetClip(_notifyRect);
        int icon = S(22);
        int iconY = _notifyRect.Y + (_notifyRect.Height - icon) / 2;
        int textX = _notifyRect.X + S(40);
        int textWidth = _notifyRect.Right - textX - S(8);
        int half = _notifyRect.Height / 2;

        if (_statusIcon != null)
        {
            using var gray = GrayscaleAttributes();
            g.DrawImage(_statusIcon, new Rectangle(_notifyRect.X + S(10), iconY, icon, icon), 0, 0, _statusIcon.Width, _statusIcon.Height, GraphicsUnit.Pixel, gray);
        }

        var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var nameFont = new Font("Segoe UI Semibold", 8.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var statusFont = new Font("Segoe UI", 7.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var nameBrush = new SolidBrush(Color.FromArgb(235, 235, 235));
        using var statusBrush = new SolidBrush(Color.FromArgb(160, 160, 160));
        g.DrawString(_statusWindow!.ProcName, nameFont, nameBrush, new RectangleF(textX, _notifyRect.Y + S(4), textWidth, half), format);
        string secondLine = _statusActivity != null ? "Running " + _statusActivity : _statusWindow.Title;
        g.DrawString(secondLine, statusFont, statusBrush, new RectangleF(textX, _notifyRect.Y + half, textWidth, half - S(2)), format);
        g.Restore(state);
    }

    private static ImageAttributes GrayscaleAttributes()
    {
        var matrix = new ColorMatrix(new[]
        {
            new[] { 0.3f, 0.3f, 0.3f, 0f, 0f },
            new[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
            new[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { 0f, 0f, 0f, 0f, 1f },
        });
        var attributes = new ImageAttributes();
        attributes.SetColorMatrix(matrix);
        return attributes;
    }

    private void DrawNotifyArrow(Graphics g)
    {
        // Arrow points up while collapsed and down while the list is expanded.
        int cx = _notifyArrowRect.X + _notifyArrowRect.Width / 2;
        int cy = _notifyArrowRect.Y + _notifyArrowRect.Height / 2;
        int hw = S(5);
        int hh = S(3);
        var chevron = NotifyExpanded
            ? new[] { new Point(cx - hw, cy - hh), new Point(cx, cy + hh), new Point(cx + hw, cy - hh) }
            : new[] { new Point(cx - hw, cy + hh), new Point(cx, cy - hh), new Point(cx + hw, cy + hh) };
        using var chevronPen = new Pen(Color.FromArgb(225, 225, 225), Math.Max(1.5f, 1.6f * UiScale))
        {
            LineJoin = LineJoin.Round,
        };
        g.DrawLines(chevronPen, chevron);
    }

    private static GraphicsPath RoundedPath(Rectangle rect, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void DrawGroups(Graphics g)
    {
        int iconSize = S(24);
        using var hoverBrush = new SolidBrush(Color.FromArgb(60, 255, 255, 255));
        using var activeBrush = new SolidBrush(Color.FromArgb(230, 230, 230, 230));
        using var fallbackBrush = new SolidBrush(Color.FromArgb(130, 70, 70, 76));
        using var letterBrush = new SolidBrush(Color.White);
        using var shadowBrush = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
        using var badgeBrush = new SolidBrush(Color.FromArgb(255, 0, 229, 255));

        foreach (var (rect, group) in _groupRects)
        {
            if (HoverGroup?.Key == group.Key)
            {
                g.FillRectangle(hoverBrush, rect);
            }

            var iconRect = new Rectangle(rect.X + (rect.Width - iconSize) / 2, rect.Y + (rect.Height - iconSize) / 2 - S(2), iconSize, iconSize);
            if (group.Icon != null)
            {
                g.DrawImage(group.Icon, iconRect);
            }
            else
            {
                g.FillRectangle(fallbackBrush, iconRect);
                string letter = group.Key.Length > 0 ? group.Key[..1].ToUpperInvariant() : "?";
                var size = g.MeasureString(letter, _badgeFont);
                g.DrawString(letter, _badgeFont, letterBrush, iconRect.X + (iconRect.Width - size.Width) / 2, iconRect.Y + (iconRect.Height - size.Height) / 2);
            }

            if (group.Items.Any(w => w.Hwnd == ActiveWindow))
            {
                g.FillRectangle(activeBrush, rect.X + S(8), rect.Bottom - S(4), rect.Width - S(16), Math.Max(2, S(2)));
            }

            if (group.Items.Count > 1)
            {
                string text = group.Items.Count.ToString();
                var size = g.MeasureString(text, _badgeFont);
                float x = rect.Right - size.Width - S(3);
                float y = rect.Top + S(1);
                g.DrawString(text, _badgeFont, shadowBrush, x + 1, y + 1);
                g.DrawString(text, _badgeFont, badgeBrush, x, y);
            }
        }
    }

    private static float ScreenScale(Screen screen)
    {
        var center = new Point(screen.Bounds.X + screen.Bounds.Width / 2, screen.Bounds.Y + screen.Bounds.Height / 2);
        IntPtr monitor = Native.MonitorFromPoint(center, Native.MONITOR_DEFAULTTOPRIMARY);
        if (Native.GetDpiForMonitor(monitor, Native.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
        {
            return dpiX / 96f;
        }

        return 1f;
    }
}

internal sealed class PreviewForm : Form
{
    private const int BaseThumbWidth = 200;
    private const int BasePad = 10;
    private const int BaseLabelHeight = 22;
    private const int BaseMaxThumbHeight = 150;

    private readonly Action<IntPtr> _onPick;
    private readonly List<IntPtr> _sources = new();
    private readonly List<IntPtr> _thumbs = new();
    private readonly List<Rectangle> _cells = new();
    private readonly List<string> _titles = new();
    private float _scale = 1f;

    public PreviewForm(Action<IntPtr> onPick)
    {
        _onPick = onPick;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(28, 28, 32);
        _ = Handle;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void ShowFor(IReadOnlyList<WindowRecord> items, Rectangle anchor, Rectangle screen, float scale)
    {
        _scale = scale;
        var hwnds = items.Select(i => i.Hwnd).ToList();
        if (!_sources.SequenceEqual(hwnds))
        {
            ClearThumbs();
            foreach (var hwnd in hwnds)
            {
                _sources.Add(hwnd);
                Native.DwmRegisterThumbnail(Handle, hwnd, out IntPtr thumb);
                _thumbs.Add(thumb);
            }
        }

        _titles.Clear();
        _titles.AddRange(items.Select(i => i.Title));

        int thumbWidth = S(BaseThumbWidth);
        int pad = S(BasePad);
        int labelHeight = S(BaseLabelHeight);
        int maxHeight = S(BaseMaxThumbHeight);

        var heights = new List<int>();
        foreach (var thumb in _thumbs)
        {
            int height = (int)(thumbWidth * 0.6);
            if (thumb != IntPtr.Zero && Native.DwmQueryThumbnailSourceSize(thumb, out Size source) == 0 && source.Width > 0)
            {
                height = (int)(thumbWidth * (source.Height / (double)source.Width));
            }

            heights.Add(Math.Min(height, maxHeight));
        }

        int rowHeight = heights.Count == 0 ? 0 : heights.Max();
        int count = _sources.Count;
        int width = count * thumbWidth + (count + 1) * pad;
        int totalHeight = pad + rowHeight + labelHeight + pad;
        int x = anchor.X + anchor.Width / 2 - width / 2;
        x = Math.Max(screen.Left, Math.Min(x, screen.Right - width));
        int y = anchor.Top - totalHeight - S(6);

        _cells.Clear();
        for (int i = 0; i < count; i++)
        {
            int cellX = pad + i * (thumbWidth + pad);
            _cells.Add(new Rectangle(cellX, 0, thumbWidth, pad + rowHeight + labelHeight));
            if (_thumbs[i] != IntPtr.Zero)
            {
                int h = heights[i];
                var dest = new Rectangle(cellX, pad + (rowHeight - h) / 2, thumbWidth, h);
                Native.UpdateThumbnail(_thumbs[i], dest);
            }
        }

        Bounds = new Rectangle(x, y, width, totalHeight);
        if (!Visible)
        {
            Show();
        }

        Invalidate();
    }

    public void HideLayer()
    {
        if (Visible)
        {
            Hide();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        using var font = new Font("Segoe UI", 8.5f * _scale, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
        var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        for (int i = 0; i < _cells.Count && i < _titles.Count; i++)
        {
            var cell = _cells[i];
            var labelRect = new Rectangle(cell.X, cell.Bottom - S(BaseLabelHeight), cell.Width, S(BaseLabelHeight));
            e.Graphics.DrawString(_titles[i], font, brush, labelRect, format);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        for (int i = 0; i < _cells.Count && i < _sources.Count; i++)
        {
            if (_cells[i].Contains(e.Location))
            {
                _onPick(_sources[i]);
                return;
            }
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ClearThumbs();
        base.OnFormClosed(e);
    }

    private int S(double value) => (int)Math.Round(value * _scale);

    private void ClearThumbs()
    {
        foreach (var thumb in _thumbs)
        {
            if (thumb != IntPtr.Zero)
            {
                Native.DwmUnregisterThumbnail(thumb);
            }
        }

        _thumbs.Clear();
        _sources.Clear();
    }
}

internal sealed class SearchBox : Form
{
    private readonly TextBox _box;
    private readonly SearchResultsForm _results;

    public SearchBox(Form owner)
    {
        Owner = owner;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.FromArgb(30, 30, 34);
        Padding = new Padding(8, 7, 8, 7);

        _results = new SearchResultsForm(OpenHit);

        _box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = BackColor,
            ForeColor = Color.FromArgb(225, 225, 225),
            Font = new Font("Segoe UI", 10f),
            PlaceholderText = "Search",
            TabStop = false,
        };
        _box.MouseDown += (_, _) =>
        {
            Activate();
            _box.TabStop = true;
            _box.Focus();
        };
        _box.TextChanged += (_, _) => RefreshResults();
        _box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (_results.SelectedHit is { } hit)
                {
                    OpenHit(hit);
                }
                else
                {
                    RunWindowsSearch(_box.Text.Trim());
                }
            }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                _results.MoveSelection(e.KeyCode == Keys.Up ? -1 : 1);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                _box.Clear();
            }
        };
        Controls.Add(_box);
        CenterBox();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        CenterBox();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _results.Close();
    }

    private void RefreshResults()
    {
        string query = _box.Text.Trim();
        var hits = query.Length == 0 ? new List<SearchHit>() : AppSearch.Find(query);
        if (hits.Count == 0)
        {
            _results.HideResults();
            return;
        }

        float scale = Owner is BarForm bar ? bar.UiScale : 1f;
        _results.ShowFor(hits, Bounds, scale);
    }

    private void OpenHit(SearchHit hit)
    {
        _results.HideResults();
        _box.Clear();
        AppSearch.Open(hit);
    }

    private void CenterBox()
    {
        int inset = Padding.Left;
        _box.Width = Math.Max(1, ClientSize.Width - inset * 2);
        _box.Location = new Point(inset, Math.Max(0, (ClientSize.Height - _box.PreferredHeight) / 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(70, 255, 255, 255));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private static void RunWindowsSearch(string query)
    {
        if (query.Length == 0)
        {
            return;
        }

        Process.Start(new ProcessStartInfo("search-ms:query=" + Uri.EscapeDataString(query)) { UseShellExecute = true });
    }
}

internal static class Theme
{
    public static readonly string BadgeFamily = FontFamily.Families.Any(f => f.Name == "Bahnschrift Condensed")
        ? "Bahnschrift Condensed"
        : "Consolas";
}

internal static class Native
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    public const int SW_HIDE = 0, SW_SHOW = 5, SW_RESTORE = 9, SW_SHOWNOACTIVATE = 4;
    public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_LAYERED = 0x80000;
    public const int GWL_EXSTYLE = -20, GWL_STYLE = -16, GCL_HICON = -14;
    public const int WS_CHILD = 0x40000000, WS_POPUP = unchecked((int)0x80000000);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
    public const uint GW_OWNER = 4, WM_GETICON = 0x7F, SMTO_ABORTIFHUNG = 0x2;
    public const int DWMWA_CLOAKED = 14;
    public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_SETPOS = 3, ABE_BOTTOM = 3, WM_APPBAR = 0x8001;
    public const uint ULW_ALPHA = 2;
    public const byte AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
    public const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    public const int VK_CONTROL = 0x11, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_MENU = 0x12, VK_K = 0x4B, VK_L = 0x4C, VK_D = 0x44, VK_LWIN = 0x5B;
    public const uint KEYEVENTF_KEYUP = 0x2;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1, MDT_EFFECTIVE_DPI = 0;
    public const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;
    public static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left, Top, Right, Bottom;

        public NativeRect(Rectangle r)
        {
            Left = r.Left;
            Top = r.Top;
            Right = r.Right;
            Bottom = r.Bottom;
        }

        public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public Point ptMinPosition;
        public Point ptMaxPosition;
        public NativeRect rcNormalPosition;
    }

    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public NativeRect rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public NativeRect rcDestination;
        public NativeRect rcSource;
        public byte opacity;
        public bool fVisible;
        public bool fSourceClientAreaOnly;
    }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    public const uint LWA_ALPHA = 2;
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] public static extern IntPtr GetClassLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint command);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string? className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);
    public const uint PW_RENDERFULLCONTENT = 2;
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
    [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref Point pptDst, ref Size psize, IntPtr hdcSrc, ref Point pprSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc callback, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hmonitor, uint dpiType, out uint dpiX, out uint dpiY);
    [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint message, ref APPBARDATA data);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out Size size);
    [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] public static extern void CopyMemory(IntPtr destination, IntPtr source, UIntPtr length);
    [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte Reserved1;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    public static List<WindowRecord> EnumerateAppWindows()
    {
        var handles = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            handles.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        var result = new List<WindowRecord>();
        foreach (var hwnd in handles)
        {
            if (!IsAppWindow(hwnd))
            {
                continue;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId)
            {
                continue;
            }

            GetWindowRect(hwnd, out var rect);
            if (IsIconic(hwnd))
            {
                // Minimized windows report an off-screen rect, so use their restore position to find the monitor.
                var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(hwnd, ref placement))
                {
                    rect = placement.rcNormalPosition;
                }
            }

            var center = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            result.Add(new WindowRecord(hwnd, TitleOf(hwnd), ProcessNameOf(pid), center));
        }

        return result;
    }

    public static void ActivateWindow(IntPtr hwnd)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        keybd_event((byte)VK_MENU, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
    }

    public static void PressStartKey()
    {
        keybd_event((byte)VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    // Win+Ctrl+D is the documented shortcut that creates a virtual desktop and switches to it.
    public static void PressNewDesktop()
    {
        keybd_event((byte)VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VK_CONTROL, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VK_D, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VK_D, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event((byte)VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event((byte)VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    public static IntPtr WindowIcon(IntPtr hwnd)
    {
        foreach (var kind in new[] { 1, 2, 0 })
        {
            if (SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)kind, IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out IntPtr icon) != IntPtr.Zero && icon != IntPtr.Zero)
            {
                return icon;
            }
        }

        return GetClassLongPtr(hwnd, GCL_HICON);
    }

    public static void UpdateThumbnail(IntPtr thumbnail, Rectangle destination)
    {
        var props = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = (uint)(DWM_TNP_RECTDESTINATION | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY),
            rcDestination = new NativeRect(destination),
            opacity = 255,
            fVisible = true,
            fSourceClientAreaOnly = false,
        };
        DwmUpdateThumbnailProperties(thumbnail, ref props);
    }

    public static void PresentBitmap(IntPtr hwnd, Bitmap bitmap, Point position, Size size)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        var info = new BITMAPINFO();
        info.bmiHeader.biSize = Marshal.SizeOf<BITMAPINFOHEADER>();
        info.bmiHeader.biWidth = size.Width;
        info.bmiHeader.biHeight = -size.Height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = 0;

        IntPtr dib = CreateDIBSection(screenDc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr previous = SelectObject(memDc, dib);

        var data = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        CopyMemory(bits, data.Scan0, (UIntPtr)(data.Stride * size.Height));
        bitmap.UnlockBits(data);

        var source = Point.Empty;
        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
        var dest = position;
        var sz = size;
        UpdateLayeredWindow(hwnd, screenDc, ref dest, ref sz, memDc, ref source, 0, ref blend, ULW_ALPHA);

        SelectObject(memDc, previous);
        DeleteObject(dib);
        DeleteDC(memDc);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    private static bool IsAppWindow(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) == 0)
        {
            return false;
        }

        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        bool appWindow = (ex & WS_EX_APPWINDOW) != 0;
        bool toolWindow = (ex & WS_EX_TOOLWINDOW) != 0;
        if (toolWindow && !appWindow)
        {
            return false;
        }

        if (!appWindow && GetWindow(hwnd, GW_OWNER) != IntPtr.Zero)
        {
            return false;
        }

        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        var className = new StringBuilder(256);
        GetClassName(hwnd, className, className.Capacity);
        string cls = className.ToString();
        return cls is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow");
    }

    private static string TitleOf(IntPtr hwnd)
    {
        var text = new StringBuilder(GetWindowTextLength(hwnd) + 1);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static readonly Dictionary<uint, string> ProcessNames = new();

    private static string ProcessNameOf(uint pid)
    {
        if (ProcessNames.TryGetValue(pid, out var name))
        {
            return name;
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception)
        {
            name = "pid" + pid;
        }

        ProcessNames[pid] = name;
        return name;
    }
}
