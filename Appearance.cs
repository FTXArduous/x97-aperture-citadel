using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Woee;

internal enum GradientDirection
{
    Horizontal,
    Vertical,
}

// Bar background settings. Stored in %APPDATA%\Woee\appearance.txt, never the registry.
internal static class Appearance
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Woee", "appearance.txt");

    static Appearance()
    {
        Load();
    }

    public static int Opacity { get; private set; } = 60;

    public static Color MainColor { get; private set; } = Color.FromArgb(40, 40, 44);

    public static GradientDirection Direction { get; private set; } = GradientDirection.Horizontal;

    public static bool StrobeEnabled { get; private set; }

    public static bool BlendEnabled { get; private set; }

    public static event Action? Changed;

    public static void Update(int opacity, Color mainColor, GradientDirection direction)
    {
        Opacity = Math.Clamp(opacity, 0, 255);
        MainColor = mainColor;
        Direction = direction;
        Save();
        Changed?.Invoke();
    }

    public static void SetStrobe(bool enabled)
    {
        StrobeEnabled = enabled;
        Save();
        Changed?.Invoke();
    }

    public static void SetBlend(bool enabled)
    {
        BlendEnabled = enabled;
        Save();
        Changed?.Invoke();
    }

    private static void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            foreach (var line in File.ReadAllLines(FilePath))
            {
                var parts = line.Split('=', 2);
                if (parts.Length != 2)
                {
                    continue;
                }

                switch (parts[0].Trim())
                {
                    case "opacity" when int.TryParse(parts[1], out int opacity):
                        Opacity = Math.Clamp(opacity, 0, 255);
                        break;
                    case "color":
                        var rgb = parts[1].Split(',');
                        if (rgb.Length == 3 && rgb.All(v => int.TryParse(v, out _)))
                        {
                            MainColor = Color.FromArgb(
                                Math.Clamp(int.Parse(rgb[0]), 0, 255),
                                Math.Clamp(int.Parse(rgb[1]), 0, 255),
                                Math.Clamp(int.Parse(rgb[2]), 0, 255));
                        }

                        break;
                    case "direction" when Enum.TryParse(parts[1], out GradientDirection direction):
                        Direction = direction;
                        break;
                    case "strobe":
                        StrobeEnabled = parts[1].Trim() == "1";
                        break;
                    case "blend":
                        BlendEnabled = parts[1].Trim() == "1";
                        break;
                }
            }
        }
        catch (IOException)
        {
            // Unreadable settings fall back to the defaults.
        }
    }

    private static void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllLines(FilePath, new[]
        {
            $"opacity={Opacity}",
            $"color={MainColor.R},{MainColor.G},{MainColor.B}",
            $"direction={Direction}",
            $"strobe={(StrobeEnabled ? 1 : 0)}",
            $"blend={(BlendEnabled ? 1 : 0)}",
        });
    }
}

internal sealed class AppearanceForm : Form
{
    private static AppearanceForm? _instance;

    private readonly TrackBar _opacitySlider = new() { Minimum = 0, Maximum = 255, TickFrequency = 32, Width = 260 };
    private readonly Label _opacityValue = new() { AutoSize = true };
    private readonly Button _colorButton = new() { Text = "Main color...", Width = 130 };
    private readonly ComboBox _directionBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _strobeBox = new() { Text = "On", AutoSize = true };
    private readonly CheckBox _blendBox = new() { Text = "On", AutoSize = true };
    private Color _mainColor;

    private AppearanceForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        BackColor = Color.FromArgb(34, 34, 34);
        ForeColor = Color.White;

        _mainColor = Appearance.MainColor;
        _opacitySlider.Value = Appearance.Opacity;
        _opacitySlider.BackColor = BackColor;
        _directionBox.Items.AddRange(new object[] { "Top to bottom", "Left to right" });
        _directionBox.SelectedIndex = Appearance.Direction == GradientDirection.Vertical ? 0 : 1;
        _directionBox.FlatStyle = FlatStyle.Flat;
        _directionBox.BackColor = Color.FromArgb(52, 52, 52);
        _directionBox.ForeColor = Color.White;
        _colorButton.FlatStyle = FlatStyle.Flat;
        _colorButton.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        layout.Controls.Add(new Label { Text = "Opacity", AutoSize = true }, 0, 0);
        var opacityRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        opacityRow.Controls.Add(_opacitySlider);
        opacityRow.Controls.Add(_opacityValue);
        layout.Controls.Add(opacityRow, 1, 0);
        layout.Controls.Add(new Label { Text = "Main color", AutoSize = true }, 0, 1);
        layout.Controls.Add(_colorButton, 1, 1);
        layout.Controls.Add(new Label { Text = "Gradient", AutoSize = true }, 0, 2);
        layout.Controls.Add(_directionBox, 1, 2);
        layout.Controls.Add(new Label { Text = "Clock strobe", AutoSize = true }, 0, 3);
        _strobeBox.ForeColor = Color.White;
        _strobeBox.Checked = Appearance.StrobeEnabled;
        layout.Controls.Add(_strobeBox, 1, 3);
        layout.Controls.Add(new Label { Text = "Blend 48 fps", AutoSize = true }, 0, 4);
        _blendBox.ForeColor = Color.White;
        _blendBox.Checked = Appearance.BlendEnabled;
        layout.Controls.Add(_blendBox, 1, 4);
        Controls.Add(layout);

        _opacitySlider.ValueChanged += (_, _) => Apply();
        _directionBox.SelectedIndexChanged += (_, _) => Apply();
        _strobeBox.CheckedChanged += (_, _) => Appearance.SetStrobe(_strobeBox.Checked);
        _blendBox.CheckedChanged += (_, _) => Appearance.SetBlend(_blendBox.Checked);
        _colorButton.Click += (_, _) => PickColor();
        UpdateOpacityLabel();
        UpdateColorButton();
    }

    // The settings gear toggles this panel: open when hidden, close when shown.
    public static void ShowSettings()
    {
        if (_instance is { IsDisposed: false, Visible: true })
        {
            _instance.Hide();
            return;
        }

        if (_instance == null || _instance.IsDisposed)
        {
            _instance = new AppearanceForm();
        }

        _instance.Show();
        _instance.BringToFront();

        // Anchor to the bottom-right corner, just above the taskbar/layer bar.
        var area = Screen.PrimaryScreen!.WorkingArea;
        _instance.Location = new Point(area.Right - _instance.Width - 12, area.Bottom - _instance.Height - 12);
    }

    private void PickColor()
    {
        using var dialog = new ColorDialog { Color = _mainColor, FullOpen = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _mainColor = dialog.Color;
            UpdateColorButton();
            Apply();
        }
    }

    private void Apply()
    {
        UpdateOpacityLabel();
        var direction = _directionBox.SelectedIndex == 0 ? GradientDirection.Vertical : GradientDirection.Horizontal;
        Appearance.Update(_opacitySlider.Value, _mainColor, direction);
    }

    private void UpdateOpacityLabel()
    {
        _opacityValue.Text = $"{_opacitySlider.Value * 100 / 255}%";
    }

    private void UpdateColorButton()
    {
        _colorButton.BackColor = _mainColor;
        _colorButton.ForeColor = _mainColor.GetBrightness() > 0.5f ? Color.Black : Color.White;
    }
}
