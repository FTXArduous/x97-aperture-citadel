using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Woee;

// Thumbnail-style hover card for the layer's "new desktop" tile. It is click-through so it never steals the tile's clicks.
internal sealed class NewDesktopTip : Form
{
    private const int WsExTransparent = 0x20;
    private const int BaseWidth = 220;
    private const int BaseHeight = 160;
    private const int BasePad = 10;
    private const int BaseThumbHeight = 78;

    private float _scale = 1f;

    public NewDesktopTip()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(12, 12, 14);
        _ = Handle;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | WsExTransparent;
            return cp;
        }
    }

    public void ShowAbove(Rectangle anchor, float scale)
    {
        _scale = scale;
        int width = S(BaseWidth);
        int height = S(BaseHeight);
        int x = anchor.X + anchor.Width / 2 - width / 2;
        int y = anchor.Top - height - S(6);
        Bounds = new Rectangle(x, y, width, height);
        if (!Visible)
        {
            Show();
        }

        Invalidate();
    }

    public void HideTip()
    {
        if (Visible)
        {
            Hide();
        }
    }

    private int S(double value) => (int)Math.Round(value * _scale);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        int pad = S(BasePad);
        using var cardBorder = new Pen(Color.FromArgb(200, 30, 30), Math.Max(1, S(2)));
        g.DrawRectangle(cardBorder, 1, 1, Width - 3, Height - 3);

        var thumb = new Rectangle(pad, pad, Width - pad * 2, S(BaseThumbHeight));
        using (var thumbFill = new SolidBrush(Color.FromArgb(34, 34, 38)))
        {
            g.FillRectangle(thumbFill, thumb);
        }

        using (var thumbBorder = new Pen(Color.FromArgb(200, 30, 30), Math.Max(1, S(1))))
        {
            g.DrawRectangle(thumbBorder, thumb);
        }

        // Plus sign centred in the thumbnail.
        int arm = S(20);
        int thickness = Math.Max(2, S(4));
        int cx = thumb.X + thumb.Width / 2;
        int cy = thumb.Y + thumb.Height / 2;
        using (var plus = new SolidBrush(Color.White))
        {
            g.FillRectangle(plus, cx - arm / 2, cy - thickness / 2, arm, thickness);
            g.FillRectangle(plus, cx - thickness / 2, cy - arm / 2, thickness, arm);
        }

        // Caption written inside the thumbnail area below the plus sign.
        using var font = new Font("Segoe UI", 8.5f * _scale, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
        var textRect = new Rectangle(pad, thumb.Bottom + S(6), Width - pad * 2, Height - thumb.Bottom - S(6) - pad);
        g.DrawString("ctrl+windows+left,\nto return to desktop\nwin+tab, desktop select", font, brush, textRect, format);
    }
}
