using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Woee;

internal sealed record SearchHit(string Title, string Subtitle, string Target);

// Searches Start menu apps and Windows Settings pages for the taskbar search box.
internal static class AppSearch
{
    private const int MaxHits = 8;

    private static readonly (string Title, string Uri)[] SettingsPages =
    {
        ("Display", "ms-settings:display"),
        ("Sound", "ms-settings:sound"),
        ("Notifications", "ms-settings:notifications"),
        ("Focus assist", "ms-settings:quiethours"),
        ("Power & sleep", "ms-settings:powersleep"),
        ("Battery", "ms-settings:batterysaver"),
        ("Storage", "ms-settings:storagesense"),
        ("Bluetooth & devices", "ms-settings:bluetooth"),
        ("Network & internet", "ms-settings:network"),
        ("Wi-Fi", "ms-settings:network-wifi"),
        ("Personalization", "ms-settings:personalization"),
        ("Taskbar", "ms-settings:taskbar"),
        ("Start", "ms-settings:personalization-start"),
        ("Lock screen", "ms-settings:lockscreen"),
        ("Apps & features", "ms-settings:appsfeatures"),
        ("Default apps", "ms-settings:defaultapps"),
        ("Accounts", "ms-settings:yourinfo"),
        ("Time & language", "ms-settings:dateandtime"),
        ("Windows Update", "ms-settings:windowsupdate"),
        ("Privacy", "ms-settings:privacy"),
        ("Gaming", "ms-settings:gaming"),
        ("Accessibility", "ms-settings:easeofaccess"),
        ("About", "ms-settings:about"),
    };

    private static List<SearchHit>? _apps;

    public static List<SearchHit> Find(string query)
    {
        _apps ??= LoadApps();
        var hits = new List<(int Score, SearchHit Hit)>();
        foreach (var hit in _apps.Concat(SettingsHits()))
        {
            int index = hit.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            int score = index == 0 ? 0 : 1;
            hits.Add((score, hit));
        }

        return hits
            .OrderBy(h => h.Score)
            .ThenBy(h => h.Hit.Title, StringComparer.OrdinalIgnoreCase)
            .Take(MaxHits)
            .Select(h => h.Hit)
            .ToList();
    }

    public static void Open(SearchHit hit)
    {
        Process.Start(new ProcessStartInfo(hit.Target) { UseShellExecute = true });
    }

    private static IEnumerable<SearchHit> SettingsHits() =>
        SettingsPages.Select(p => new SearchHit(p.Title, "Settings", p.Uri));

    private static List<SearchHit> LoadApps()
    {
        var apps = new Dictionary<string, SearchHit>(StringComparer.OrdinalIgnoreCase);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        };

        foreach (var root in roots)
        {
            var programs = Path.Combine(root, "Programs");
            if (!Directory.Exists(programs))
            {
                continue;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(programs, "*.lnk", SearchOption.AllDirectories))
                {
                    string title = Path.GetFileNameWithoutExtension(file);
                    if (title.Contains("uninstall", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    apps.TryAdd(title, new SearchHit(title, "App", file));
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return apps.Values.ToList();
    }
}

// Borderless list shown just above the taskbar search box. It never takes focus, so typing stays in the search box.
internal sealed class SearchResultsForm : Form
{
    private const int BaseRowHeight = 28;
    private const int BasePad = 8;

    private readonly Action<SearchHit> _onPick;
    private readonly List<SearchHit> _hits = new();
    private int _selected = -1;
    private float _scale = 1f;

    public SearchResultsForm(Action<SearchHit> onPick)
    {
        _onPick = onPick;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(30, 30, 34);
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

    public bool HasHits => _hits.Count > 0;

    public SearchHit? SelectedHit => _selected >= 0 && _selected < _hits.Count ? _hits[_selected] : null;

    public void ShowFor(IReadOnlyList<SearchHit> hits, Rectangle anchor, float scale)
    {
        _scale = scale;
        _hits.Clear();
        _hits.AddRange(hits);
        _selected = _hits.Count > 0 ? 0 : -1;

        int height = _hits.Count * S(BaseRowHeight) + S(BasePad);
        Bounds = new Rectangle(anchor.X, anchor.Top - height - S(4), anchor.Width, height);
        if (!Visible)
        {
            Show();
        }

        Invalidate();
    }

    public void HideResults()
    {
        _hits.Clear();
        _selected = -1;
        if (Visible)
        {
            Hide();
        }
    }

    public void MoveSelection(int delta)
    {
        if (_hits.Count == 0)
        {
            return;
        }

        _selected = (_selected + delta + _hits.Count) % _hits.Count;
        Invalidate();
    }

    private int S(double value) => (int)Math.Round(value * _scale);

    private int RowAt(Point p)
    {
        int row = (p.Y - S(BasePad) / 2) / S(BaseRowHeight);
        return row >= 0 && row < _hits.Count && p.Y >= 0 ? row : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int row = RowAt(e.Location);
        if (row >= 0 && row != _selected)
        {
            _selected = row;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int row = RowAt(e.Location);
        if (e.Button == MouseButtons.Left && row >= 0)
        {
            _onPick(_hits[row]);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        int rowHeight = S(BaseRowHeight);
        int pad = S(BasePad) / 2;
        using var titleFont = new Font("Segoe UI", 9f * _scale, FontStyle.Regular, GraphicsUnit.Point);
        using var subFont = new Font("Segoe UI", 7.5f * _scale, FontStyle.Regular, GraphicsUnit.Point);
        using var titleBrush = new SolidBrush(Color.FromArgb(230, 230, 230));
        using var subBrush = new SolidBrush(Color.FromArgb(150, 150, 150));
        using var hoverBrush = new SolidBrush(Color.FromArgb(60, 255, 255, 255));
        using var titleFormat = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var subFormat = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        for (int i = 0; i < _hits.Count; i++)
        {
            var row = new Rectangle(pad, pad + i * rowHeight, Width - pad * 2, rowHeight);
            if (i == _selected)
            {
                g.FillRectangle(hoverBrush, row);
            }

            var subWidth = (int)(row.Width * 0.35);
            var titleRect = new Rectangle(row.X + S(6), row.Y, row.Width - subWidth - S(12), row.Height);
            var subRect = new Rectangle(row.Right - subWidth - S(6), row.Y, subWidth, row.Height);
            g.DrawString(_hits[i].Title, titleFont, titleBrush, titleRect, titleFormat);
            g.DrawString(_hits[i].Subtitle, subFont, subBrush, subRect, subFormat);
        }
    }
}
