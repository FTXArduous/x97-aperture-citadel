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

    public static bool MainColorEnabled { get; private set; } = true;

    public static bool StrobeEnabled { get; private set; }

    public static bool BlendEnabled { get; private set; }

    public static bool MixEnabled { get; private set; }

    public static int MixDivision { get; private set; }

    public static bool MetalEnabled { get; private set; }

    public static int MetalStyle { get; private set; }

    public static bool GlassEnabled { get; private set; }

    public static int GlassSeed { get; private set; }

    // Bubble density, 0 to 100. Zero turns the effect off.
    public static int BubbleAmount { get; private set; }

    // karrahhtru strength, 0 to 100. One value drives the corner opacity, vertical pipe shading and 45 degree sheen.
    public static int KarrahhtruAmount { get; private set; }

    // Flame strength behind the bar layers, 0 to 100. Zero turns the effect off.
    public static int FlameAmount { get; private set; }

    // Laser density, 0 to 100. Zero turns the effect off.
    public static int LaserAmount { get; private set; }

    // Laser pattern, 0 to Lasers.StyleCount - 1.
    public static int LaserStyle { get; private set; }

    private static readonly bool[] MixColorOn = Enumerable.Repeat(true, ColorMix.DefaultPalette.Length).ToArray();

    // Editable copy of the 14 mix colors; starts from the defaults.
    private static readonly Color[] MixPalette = (Color[])ColorMix.DefaultPalette.Clone();

    public static bool IsMixColorOn(int index) => MixColorOn[index];

    public static Color MixColor(int index) => MixPalette[index];

    public static void SetMixPaletteColor(int index, Color color)
    {
        MixPalette[index] = Color.FromArgb(color.R, color.G, color.B);
        Save();
        Changed?.Invoke();
    }

    private static readonly bool[] LaserColorOn = Enumerable.Repeat(true, Lasers.DefaultPalette.Length).ToArray();

    // Editable copy of the laser colors; starts from the defaults.
    private static readonly Color[] LaserPalette = (Color[])Lasers.DefaultPalette.Clone();

    public static bool IsLaserColorOn(int index) => LaserColorOn[index];

    public static Color LaserColor(int index) => LaserPalette[index];

    public static Color[] EnabledLaserColors() => LaserPalette.Where((_, i) => LaserColorOn[i]).ToArray();

    public static void SetLaserPaletteColor(int index, Color color)
    {
        LaserPalette[index] = Color.FromArgb(color.R, color.G, color.B);
        Save();
        Changed?.Invoke();
    }

    // At least one laser color always stays on.
    public static void SetLaserColor(int index, bool on)
    {
        if (!on && LaserColorOn[index] && LaserColorOn.Count(c => c) <= 1)
        {
            return;
        }

        LaserColorOn[index] = on;
        Save();
        Changed?.Invoke();
    }

    public static event Action? Changed;

    public static void Update(int opacity, Color mainColor, GradientDirection direction)
    {
        Opacity = Math.Clamp(opacity, 0, 255);
        MainColor = mainColor;
        Direction = direction;
        Save();
        Changed?.Invoke();
    }

    public static void SetMainColorEnabled(bool enabled)
    {
        MainColorEnabled = enabled;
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

    public static void SetMix(bool enabled)
    {
        MixEnabled = enabled;
        Save();
        Changed?.Invoke();
    }

    public static void SetMixDivision(int division)
    {
        MixDivision = Math.Clamp(division, 0, ColorMix.DivisionLabels.Length - 1);
        Save();
        Changed?.Invoke();
    }

    // At least one mix color always stays on.
    public static void SetMixColor(int index, bool on)
    {
        if (!on && MixColorOn[index] && MixColorOn.Count(c => c) <= 1)
        {
            return;
        }

        MixColorOn[index] = on;
        Save();
        Changed?.Invoke();
    }

    public static void SetMetal(bool enabled)
    {
        MetalEnabled = enabled;
        Save();
        Changed?.Invoke();
    }

    public static void SetMetalStyle(int style)
    {
        MetalStyle = Math.Clamp(style, 0, MetalTexture.StyleCount - 1);
        Save();
        Changed?.Invoke();
    }

    public static void SetGlass(bool enabled)
    {
        GlassEnabled = enabled;
        Save();
        Changed?.Invoke();
    }

    public static void SetGlassSeed(int seed)
    {
        GlassSeed = Math.Clamp(seed, 0, MetalTexture.GlassCount - 1);
        Save();
        Changed?.Invoke();
    }

    public static void SetBubbles(int amount)
    {
        BubbleAmount = Math.Clamp(amount, 0, 100);
        Save();
        Changed?.Invoke();
    }

    public static void SetKarrahhtru(int amount)
    {
        KarrahhtruAmount = Math.Clamp(amount, 0, 100);
        Save();
        Changed?.Invoke();
    }

    public static void SetFlame(int amount)
    {
        FlameAmount = Math.Clamp(amount, 0, 100);
        Save();
        Changed?.Invoke();
    }

    public static void SetLasers(int amount)
    {
        LaserAmount = Math.Clamp(amount, 0, 100);
        Save();
        Changed?.Invoke();
    }

    public static void SetLaserStyle(int style)
    {
        LaserStyle = Math.Clamp(style, 0, Lasers.StyleCount - 1);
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
                    case "maincolor":
                        MainColorEnabled = parts[1].Trim() == "1";
                        break;
                    case "strobe":
                        StrobeEnabled = parts[1].Trim() == "1";
                        break;
                    case "blend":
                        BlendEnabled = parts[1].Trim() == "1";
                        break;
                    case "mix":
                        MixEnabled = parts[1].Trim() == "1";
                        break;
                    case "division" when int.TryParse(parts[1], out int division):
                        MixDivision = Math.Clamp(division, 0, ColorMix.DivisionLabels.Length - 1);
                        break;
                    case "mixpalette":
                        var hex = parts[1].Split(',');
                        if (hex.Length == MixPalette.Length && hex.All(h => h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out _)))
                        {
                            for (int i = 0; i < MixPalette.Length; i++)
                            {
                                int argb = Convert.ToInt32(hex[i], 16);
                                MixPalette[i] = Color.FromArgb((argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);
                            }
                        }

                        break;
                    case "mixcolors" when parts[1].Trim().Length == MixColorOn.Length:
                        var mask = parts[1].Trim();
                        for (int i = 0; i < MixColorOn.Length; i++)
                        {
                            MixColorOn[i] = mask[i] == '1';
                        }

                        if (!MixColorOn.Any(c => c))
                        {
                            Array.Fill(MixColorOn, true);
                        }

                        break;
                    case "lasercolors" when parts[1].Trim().Length == LaserColorOn.Length:
                        var laserMask = parts[1].Trim();
                        for (int i = 0; i < LaserColorOn.Length; i++)
                        {
                            LaserColorOn[i] = laserMask[i] == '1';
                        }

                        if (!LaserColorOn.Any(c => c))
                        {
                            Array.Fill(LaserColorOn, true);
                        }

                        break;
                    case "laserpalette":
                        var laserHex = parts[1].Split(',');
                        if (laserHex.Length == LaserPalette.Length && laserHex.All(h => h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out _)))
                        {
                            for (int i = 0; i < LaserPalette.Length; i++)
                            {
                                int argb = Convert.ToInt32(laserHex[i], 16);
                                LaserPalette[i] = Color.FromArgb((argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);
                            }
                        }

                        break;
                    case "metal":
                        MetalEnabled = parts[1].Trim() == "1";
                        break;
                    case "metalstyle" when int.TryParse(parts[1], out int metalStyle):
                        MetalStyle = Math.Clamp(metalStyle, 0, MetalTexture.StyleCount - 1);
                        break;
                    case "glass":
                        GlassEnabled = parts[1].Trim() == "1";
                        break;
                    case "glassseed" when int.TryParse(parts[1], out int glassSeed):
                        GlassSeed = Math.Clamp(glassSeed, 0, MetalTexture.GlassCount - 1);
                        break;
                    case "bubbles" when int.TryParse(parts[1], out int bubbles):
                        BubbleAmount = Math.Clamp(bubbles, 0, 100);
                        break;
                    case "karrahhtru" when int.TryParse(parts[1], out int karrahhtru):
                        KarrahhtruAmount = Math.Clamp(karrahhtru, 0, 100);
                        break;
                    case "flame" when int.TryParse(parts[1], out int flame):
                        FlameAmount = Math.Clamp(flame, 0, 100);
                        break;
                    case "lasers" when int.TryParse(parts[1], out int lasers):
                        LaserAmount = Math.Clamp(lasers, 0, 100);
                        break;
                    case "laserstyle" when int.TryParse(parts[1], out int laserStyle):
                        LaserStyle = Math.Clamp(laserStyle, 0, Lasers.StyleCount - 1);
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
            $"maincolor={(MainColorEnabled ? 1 : 0)}",
            $"strobe={(StrobeEnabled ? 1 : 0)}",
            $"blend={(BlendEnabled ? 1 : 0)}",
            $"mix={(MixEnabled ? 1 : 0)}",
            $"division={MixDivision}",
            $"metal={(MetalEnabled ? 1 : 0)}",
            $"metalstyle={MetalStyle}",
            $"glass={(GlassEnabled ? 1 : 0)}",
            $"glassseed={GlassSeed}",
            $"bubbles={BubbleAmount}",
            $"karrahhtru={KarrahhtruAmount}",
            $"flame={FlameAmount}",
            $"lasers={LaserAmount}",
            $"laserstyle={LaserStyle}",
            $"lasercolors={new string(LaserColorOn.Select(on => on ? '1' : '0').ToArray())}",
            $"laserpalette={string.Join(",", LaserPalette.Select(c => (c.R << 16 | c.G << 8 | c.B).ToString("X6")))}",
            $"mixcolors={new string(MixColorOn.Select(on => on ? '1' : '0').ToArray())}",
            $"mixpalette={string.Join(",", MixPalette.Select(c => (c.R << 16 | c.G << 8 | c.B).ToString("X6")))}",
        });
    }
}

internal sealed class AppearanceForm : Form
{
    private static AppearanceForm? _instance;

    private readonly TrackBar _opacitySlider = new() { Minimum = 0, Maximum = 255, TickFrequency = 32, Width = 260 };
    private readonly Label _opacityValue = new() { AutoSize = true };
    private readonly TrackBar _bubbleSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 260 };
    private readonly Label _bubbleValue = new() { AutoSize = true };
    private readonly TrackBar _karrahhtruSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 260 };
    private readonly Label _karrahhtruValue = new() { AutoSize = true };
    private readonly TrackBar _flameSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 260 };
    private readonly Label _flameValue = new() { AutoSize = true };
    private readonly TrackBar _laserSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 260 };
    private readonly Label _laserValue = new() { AutoSize = true };
    private readonly Button _laserPrev = new() { Text = "<", Width = 36 };
    private readonly Button _laserNext = new() { Text = ">", Width = 36 };
    private readonly Label _laserLabel = new() { AutoSize = true, Width = 110, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Button _colorButton = new() { Text = "Main color...", Width = 130 };
    private readonly CheckBox _mainBox = new() { Text = "On", AutoSize = true };
    private readonly ComboBox _directionBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _strobeBox = new() { Text = "On", AutoSize = true };
    private readonly CheckBox _blendBox = new() { Text = "On", AutoSize = true };
    private readonly CheckBox _mixBox = new() { Text = "On", AutoSize = true };
    private readonly ComboBox _divisionBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _metalBox = new() { Text = "On", AutoSize = true };
    private readonly Button _metalPrev = new() { Text = "<", Width = 36 };
    private readonly Button _metalNext = new() { Text = ">", Width = 36 };
    private readonly Label _metalLabel = new() { AutoSize = true, Width = 90, TextAlign = ContentAlignment.MiddleCenter };
    private readonly CheckBox _glassBox = new() { Text = "On", AutoSize = true };
    private readonly Button _glassPrev = new() { Text = "<", Width = 36 };
    private readonly Button _glassNext = new() { Text = ">", Width = 36 };
    private readonly Label _glassLabel = new() { AutoSize = true, Width = 110, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Button[] _swatches = new Button[ColorMix.DefaultPalette.Length];
    private readonly Button[] _laserSwatches = new Button[Lasers.DefaultPalette.Length];
    private readonly ToolTip _swatchTip = new();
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
        var colorRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _mainBox.ForeColor = Color.White;
        _mainBox.Checked = Appearance.MainColorEnabled;
        colorRow.Controls.Add(_colorButton);
        colorRow.Controls.Add(_mainBox);
        layout.Controls.Add(colorRow, 1, 1);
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
        layout.Controls.Add(new Label { Text = "14-color mix", AutoSize = true }, 0, 5);
        _mixBox.ForeColor = Color.White;
        _mixBox.Checked = Appearance.MixEnabled;
        layout.Controls.Add(_mixBox, 1, 5);
        layout.Controls.Add(new Label { Text = "Mix division", AutoSize = true }, 0, 6);
        _divisionBox.Items.AddRange(ColorMix.DivisionLabels);
        _divisionBox.SelectedIndex = Appearance.MixDivision;
        _divisionBox.FlatStyle = FlatStyle.Flat;
        _divisionBox.BackColor = Color.FromArgb(52, 52, 52);
        _divisionBox.ForeColor = Color.White;
        layout.Controls.Add(_divisionBox, 1, 6);
        layout.Controls.Add(new Label { Text = "Metal plates", AutoSize = true }, 0, 7);
        _metalBox.ForeColor = Color.White;
        _metalBox.Checked = Appearance.MetalEnabled;
        layout.Controls.Add(_metalBox, 1, 7);
        layout.Controls.Add(new Label { Text = "Metal style", AutoSize = true }, 0, 8);
        var metalRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _metalPrev.FlatStyle = FlatStyle.Flat;
        _metalNext.FlatStyle = FlatStyle.Flat;
        _metalPrev.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        _metalNext.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        metalRow.Controls.Add(_metalPrev);
        metalRow.Controls.Add(_metalLabel);
        metalRow.Controls.Add(_metalNext);
        layout.Controls.Add(metalRow, 1, 8);
        UpdateMetalLabel();
        layout.Controls.Add(new Label { Text = "Mookeizel's glass", AutoSize = true }, 0, 9);
        _glassBox.ForeColor = Color.White;
        _glassBox.Checked = Appearance.GlassEnabled;
        layout.Controls.Add(_glassBox, 1, 9);
        layout.Controls.Add(new Label { Text = "Glass pattern", AutoSize = true }, 0, 10);
        var glassRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _glassPrev.FlatStyle = FlatStyle.Flat;
        _glassNext.FlatStyle = FlatStyle.Flat;
        _glassPrev.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        _glassNext.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        glassRow.Controls.Add(_glassPrev);
        glassRow.Controls.Add(_glassLabel);
        glassRow.Controls.Add(_glassNext);
        layout.Controls.Add(glassRow, 1, 10);
        UpdateGlassLabel();

        var swatchGrid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(16, 0, 0, 0) };
        var swatchTitle = new Label { Text = "Mix colors (14)", AutoSize = true, ForeColor = Color.White };
        swatchGrid.Controls.Add(swatchTitle, 0, 0);
        swatchGrid.SetColumnSpan(swatchTitle, 2);
        for (int i = 0; i < _swatches.Length; i++)
        {
            int index = i;
            _swatches[i] = new Button
            {
                Width = 56,
                Height = 24,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(2),
            };
            _swatchTip.SetToolTip(_swatches[i], "Click: on/off. Right-click: pick any color.");
            _swatches[i].Click += (_, _) =>
            {
                Appearance.SetMixColor(index, !Appearance.IsMixColorOn(index));
                UpdateSwatches();
            };
            _swatches[i].MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    PickSwatchColor(index);
                }
            };
            swatchGrid.Controls.Add(_swatches[i], i % 2, i / 2 + 1);
        }

        UpdateSwatches();

        var laserSwatchGrid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(16, 8, 0, 0) };
        var laserSwatchTitle = new Label { Text = "Laser colors (8)", AutoSize = true, ForeColor = Color.White };
        laserSwatchGrid.Controls.Add(laserSwatchTitle, 0, 0);
        laserSwatchGrid.SetColumnSpan(laserSwatchTitle, 2);
        for (int i = 0; i < _laserSwatches.Length; i++)
        {
            int index = i;
            _laserSwatches[i] = new Button
            {
                Width = 56,
                Height = 24,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(2),
            };
            _swatchTip.SetToolTip(_laserSwatches[i], "Click: on/off. Right-click: pick any color.");
            _laserSwatches[i].Click += (_, _) =>
            {
                Appearance.SetLaserColor(index, !Appearance.IsLaserColorOn(index));
                UpdateLaserSwatches();
            };
            _laserSwatches[i].MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    PickLaserColor(index);
                }
            };
            laserSwatchGrid.Controls.Add(_laserSwatches[i], i % 2, i / 2 + 1);
        }

        UpdateLaserSwatches();
        var swatchColumn = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        swatchColumn.Controls.Add(swatchGrid);
        swatchColumn.Controls.Add(laserSwatchGrid);
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        var leftColumn = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var bubbleRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _bubbleSlider.Value = Appearance.BubbleAmount;
        bubbleRow.Controls.Add(new Label { Text = "Bubbles", AutoSize = true, Width = 90 });
        bubbleRow.Controls.Add(_bubbleSlider);
        bubbleRow.Controls.Add(_bubbleValue);
        var karrahhtruRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _karrahhtruSlider.Value = Appearance.KarrahhtruAmount;
        karrahhtruRow.Controls.Add(new Label { Text = "karrahhtru", AutoSize = true, Width = 90 });
        karrahhtruRow.Controls.Add(_karrahhtruSlider);
        karrahhtruRow.Controls.Add(_karrahhtruValue);
        var flameRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _flameSlider.Value = Appearance.FlameAmount;
        flameRow.Controls.Add(new Label { Text = "Flame", AutoSize = true, Width = 90 });
        flameRow.Controls.Add(_flameSlider);
        flameRow.Controls.Add(_flameValue);
        var laserRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _laserSlider.Value = Appearance.LaserAmount;
        laserRow.Controls.Add(new Label { Text = "Lasers", AutoSize = true, Width = 90 });
        laserRow.Controls.Add(_laserSlider);
        laserRow.Controls.Add(_laserValue);
        var laserStyleRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        laserStyleRow.Controls.Add(new Label { Text = "Laser style", AutoSize = true, Width = 90 });
        laserStyleRow.Controls.Add(_laserPrev);
        laserStyleRow.Controls.Add(_laserLabel);
        laserStyleRow.Controls.Add(_laserNext);
        leftColumn.Controls.Add(bubbleRow);
        leftColumn.Controls.Add(karrahhtruRow);
        leftColumn.Controls.Add(flameRow);
        leftColumn.Controls.Add(laserRow);
        leftColumn.Controls.Add(laserStyleRow);
        leftColumn.Controls.Add(layout);
        root.Controls.Add(leftColumn);
        root.Controls.Add(swatchColumn);
        Controls.Add(root);

        _bubbleSlider.ValueChanged += (_, _) =>
        {
            Appearance.SetBubbles(_bubbleSlider.Value);
            _bubbleValue.Text = $"{_bubbleSlider.Value}%";
        };
        _bubbleValue.Text = $"{_bubbleSlider.Value}%";

        _karrahhtruSlider.ValueChanged += (_, _) =>
        {
            Appearance.SetKarrahhtru(_karrahhtruSlider.Value);
            _karrahhtruValue.Text = $"{_karrahhtruSlider.Value}%";
        };
        _karrahhtruValue.Text = $"{_karrahhtruSlider.Value}%";

        _flameSlider.ValueChanged += (_, _) =>
        {
            Appearance.SetFlame(_flameSlider.Value);
            _flameValue.Text = $"{_flameSlider.Value}%";
        };
        _flameValue.Text = $"{_flameSlider.Value}%";

        _laserSlider.ValueChanged += (_, _) =>
        {
            Appearance.SetLasers(_laserSlider.Value);
            _laserValue.Text = $"{_laserSlider.Value}%";
        };
        _laserValue.Text = $"{_laserSlider.Value}%";
        _laserPrev.Click += (_, _) => StepLaser(-1);
        _laserNext.Click += (_, _) => StepLaser(1);
        UpdateLaserLabel();

        _opacitySlider.ValueChanged += (_, _) => Apply();
        _directionBox.SelectedIndexChanged += (_, _) => Apply();
        _strobeBox.CheckedChanged += (_, _) => Appearance.SetStrobe(_strobeBox.Checked);
        _blendBox.CheckedChanged += (_, _) => Appearance.SetBlend(_blendBox.Checked);
        _mixBox.CheckedChanged += (_, _) => Appearance.SetMix(_mixBox.Checked);
        _divisionBox.SelectedIndexChanged += (_, _) => Appearance.SetMixDivision(_divisionBox.SelectedIndex);
        _metalBox.CheckedChanged += (_, _) => Appearance.SetMetal(_metalBox.Checked);
        _metalPrev.Click += (_, _) => StepMetal(-1);
        _metalNext.Click += (_, _) => StepMetal(1);
        _glassBox.CheckedChanged += (_, _) => Appearance.SetGlass(_glassBox.Checked);
        _glassPrev.Click += (_, _) => StepGlass(-1);
        _glassNext.Click += (_, _) => StepGlass(1);
        _mainBox.CheckedChanged += (_, _) => Appearance.SetMainColorEnabled(_mainBox.Checked);
        _colorButton.Click += (_, _) => PickColor();
        UpdateOpacityLabel();
        UpdateColorButton();
    }

    // Selected swatches get a white border; deselected ones get a thin dark border.
    private void UpdateSwatches()
    {
        for (int i = 0; i < _swatches.Length; i++)
        {
            bool on = Appearance.IsMixColorOn(i);
            _swatches[i].BackColor = Appearance.MixColor(i);
            _swatches[i].FlatAppearance.BorderSize = on ? 3 : 1;
            _swatches[i].FlatAppearance.BorderColor = on ? Color.White : Color.FromArgb(70, 70, 70);
        }
    }

    private void PickSwatchColor(int index)
    {
        using var dialog = new ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = Appearance.MixColor(index),
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            Appearance.SetMixPaletteColor(index, dialog.Color);
            UpdateSwatches();
        }
    }

    // Same look as the mix swatches: white border when on, thin dark border when off.
    private void UpdateLaserSwatches()
    {
        for (int i = 0; i < _laserSwatches.Length; i++)
        {
            bool on = Appearance.IsLaserColorOn(i);
            _laserSwatches[i].BackColor = Appearance.LaserColor(i);
            _laserSwatches[i].FlatAppearance.BorderSize = on ? 3 : 1;
            _laserSwatches[i].FlatAppearance.BorderColor = on ? Color.White : Color.FromArgb(70, 70, 70);
        }
    }

    private void PickLaserColor(int index)
    {
        using var dialog = new ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = Appearance.LaserColor(index),
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            Appearance.SetLaserPaletteColor(index, dialog.Color);
            UpdateLaserSwatches();
        }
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

    private void StepMetal(int step)
    {
        int count = MetalTexture.StyleCount;
        Appearance.SetMetalStyle((Appearance.MetalStyle + step + count) % count);
        UpdateMetalLabel();
    }

    private void UpdateMetalLabel()
    {
        _metalLabel.Text = $"Style {Appearance.MetalStyle + 1} of {MetalTexture.StyleCount}";
    }

    private void StepGlass(int step)
    {
        int count = MetalTexture.GlassCount;
        Appearance.SetGlassSeed((Appearance.GlassSeed + step + count) % count);
        UpdateGlassLabel();
    }

    private void UpdateGlassLabel()
    {
        _glassLabel.Text = $"Glass {Appearance.GlassSeed + 1} of {MetalTexture.GlassCount}";
    }

    private void StepLaser(int step)
    {
        int count = Lasers.StyleCount;
        Appearance.SetLaserStyle((Appearance.LaserStyle + step + count) % count);
        UpdateLaserLabel();
    }

    private void UpdateLaserLabel()
    {
        _laserLabel.Text = $"Style {Appearance.LaserStyle + 1} of {Lasers.StyleCount}";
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
