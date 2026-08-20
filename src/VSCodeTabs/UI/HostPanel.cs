namespace VSCodeTabs.UI;

/// <summary>
/// Conteneur qui accueille les fenetres reparentees. Il ne peint que du vide:
/// des qu'une fenetre est embarquee, elle recouvre entierement la surface.
/// </summary>
public sealed class HostPanel : Control
{
    private bool _showEmptyMessage = true;

    public HostPanel()
    {
        // Pas de double buffering: ce conteneur accueille des fenetres appartenant a
        // d'autres processus, et un bascullement de buffer repeindrait par-dessus.
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.Content;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            // WS_CLIPCHILDREN: le conteneur ne peint jamais la zone occupee par la
            // fenetre amarree. Sans ca son fond passe par-dessus a chaque redessin.
            parameters.Style |= unchecked((int)0x02000000);
            return parameters;
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]

    public string EmptyTitle { get; set; } = "Aucune fenetre detectee";

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]

    public string EmptyHint { get; set; } =
        "Ouvrez VSCode, elle sera capturee automatiquement.\r\nOu cliquez sur + pour lancer une nouvelle instance.";

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]

    public bool ShowEmptyMessage
    {
        get => _showEmptyMessage;
        set
        {
            if (_showEmptyMessage == value) return;
            _showEmptyMessage = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Content);
        if (!_showEmptyMessage) return;

        var area = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);

        using var titleFont = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Point);
        using var hintFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);

        var titleRect = new Rectangle(area.X, area.Y + area.Height / 2 - LogicalToDeviceUnits(60),
            area.Width, LogicalToDeviceUnits(40));
        var hintRect = new Rectangle(area.X, titleRect.Bottom + LogicalToDeviceUnits(4),
            area.Width, LogicalToDeviceUnits(60));

        TextRenderer.DrawText(e.Graphics, EmptyTitle, titleFont, titleRect, Theme.TextInactive,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);

        TextRenderer.DrawText(e.Graphics, EmptyHint, hintFont, hintRect,
            Color.FromArgb(120, 120, 120),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
    }
}
