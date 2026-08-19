using System.Drawing.Drawing2D;

namespace VSCodeTabs.UI;

/// <summary>Rendu sombre pour les menus contextuels, aligne sur le theme de l'application.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled
            ? (e.Item.Selected ? Theme.TextActive : Color.FromArgb(220, 220, 220))
            : Theme.TextInactive;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        var bounds = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        e.Graphics.DrawRectangle(pen, bounds);
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.TitleBar;
        public override Color MenuItemSelected => Theme.ButtonHover;
        public override Color MenuItemSelectedGradientBegin => Theme.ButtonHover;
        public override Color MenuItemSelectedGradientEnd => Theme.ButtonHover;
        public override Color MenuItemBorder => Theme.ButtonHover;
        public override Color MenuBorder => Theme.Border;
        public override Color ImageMarginGradientBegin => Theme.TitleBar;
        public override Color ImageMarginGradientMiddle => Theme.TitleBar;
        public override Color ImageMarginGradientEnd => Theme.TitleBar;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
    }
}

/// <summary>Pastille de couleur utilisee comme icone dans le sous-menu des couleurs.</summary>
public static class ColorSwatch
{
    public static Image Create(Color color, bool selected, int size = 14)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var circle = new Rectangle(1, 1, size - 3, size - 3);

        if (color.IsEmpty)
        {
            using var pen = new Pen(Theme.TextInactive, 1.4f);
            g.DrawEllipse(pen, circle);
            g.DrawLine(pen, circle.Left + 2, circle.Bottom - 2, circle.Right - 2, circle.Top + 2);
        }
        else
        {
            using var brush = new SolidBrush(color);
            g.FillEllipse(brush, circle);
        }

        if (selected)
        {
            using var ring = new Pen(Theme.TextActive, 1.4f);
            g.DrawEllipse(ring, 0, 0, size - 1, size - 1);
        }

        return bitmap;
    }
}
