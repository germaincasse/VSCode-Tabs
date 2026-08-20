using System.ComponentModel;
using System.Drawing.Drawing2D;
using VSCodeTabs.Core;

namespace VSCodeTabs.UI;

public sealed class TabInfo
{
    public IntPtr Key { get; init; }
    public string Text { get; set; } = string.Empty;
    public string Tooltip { get; set; } = string.Empty;
    public ClaudeState State { get; set; } = ClaudeState.None;
    public Color? Accent { get; set; }
}

/// <summary>
/// Barre d'onglets dessinee a la main, qui fait aussi office de barre de titre:
/// la zone vide deplace la fenetre, et les boutons systeme sont a droite.
/// </summary>
public sealed class TabStrip : Control
{
    private const int DragThreshold = 6;
    private const int SpinnerFrameMs = 40;
    private const int SpinnerDegreesPerFrame = 13;

    private readonly List<TabInfo> _tabs = new();
    private readonly List<Rectangle> _tabBounds = new();

    private Rectangle _newTabBounds;
    private Rectangle _minimizeBounds;
    private Rectangle _maximizeBounds;
    private Rectangle _closeBounds;

    private int _hoverTab = -1;
    private bool _hoverTabClose;
    private int _hoverButton = -1; // 0 = nouveau, 1 = reduire, 2 = agrandir, 3 = fermer

    private int _pressedTab = -1;
    private Point _pressOrigin;
    private bool _reordering;

    // Un clic qui ferme le menu contextuel ne doit rien declencher d'autre.
    private DateTime _swallowClicksUntilUtc = DateTime.MinValue;

    private readonly System.Windows.Forms.Timer _spinner;
    private int _spinnerAngle;

    private readonly ToolTip _toolTip = new() { InitialDelay = 700, ReshowDelay = 300 };
    private IntPtr _toolTipKey = IntPtr.Zero;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int MaxTabWidth { get; set; } = 240;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IntPtr ActiveKey { get; set; } = IntPtr.Zero;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HostMaximized { get; set; }

    public event Action<IntPtr>? TabActivated;
    public event Action<IntPtr>? TabCloseRequested;
    public event Action<IntPtr, Point>? TabContextMenu;
    public event Action<int, int>? TabMoved;
    public event Action? NewTabRequested;
    public event Action? MinimizeRequested;
    public event Action? MaximizeToggleRequested;
    public event Action? CloseRequested;
    public event Action? CaptionDragStarted;

    public TabStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.TitleBar;
        Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);

        _spinner = new System.Windows.Forms.Timer { Interval = SpinnerFrameMs };
        _spinner.Tick += (_, _) =>
        {
            _spinnerAngle = (_spinnerAngle + SpinnerDegreesPerFrame) % 360;
            InvalidateBusyTabs();
        };
    }

    private int S(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

    public IReadOnlyList<TabInfo> Tabs => _tabs;

    public void SetTabs(IReadOnlyList<TabInfo> tabs)
    {
        _tabs.Clear();
        _tabs.AddRange(tabs);
        if (_hoverTab >= _tabs.Count) _hoverTab = -1;
        if (_pressedTab >= _tabs.Count) _pressedTab = -1;
        RecomputeLayout();
        SyncSpinner();
        Invalidate();
    }

    /// <summary>Ignore les clics pendant un court instant, le temps que le menu contextuel se ferme.</summary>
    public void SwallowNextClicks(int milliseconds = 250)
    {
        _swallowClicksUntilUtc = DateTime.UtcNow.AddMilliseconds(milliseconds);
        _pressedTab = -1;
        _reordering = false;
    }

    private bool ClicksSwallowed => DateTime.UtcNow < _swallowClicksUntilUtc;

    private void SyncSpinner()
    {
        bool needed = _tabs.Any(t => t.State == ClaudeState.Busy);
        if (needed == _spinner.Enabled) return;

        _spinner.Enabled = needed;
        if (!needed) _spinnerAngle = 0;
    }

    private void InvalidateBusyTabs()
    {
        for (int i = 0; i < _tabBounds.Count && i < _tabs.Count; i++)
        {
            if (_tabs[i].State != ClaudeState.Busy) continue;
            Invalidate(IndicatorBoundsOf(_tabBounds[i]));
        }
    }

    // ---------------- Layout ----------------

    private void RecomputeLayout()
    {
        _tabBounds.Clear();

        int h = Height;
        int buttonWidth = S(46);
        int newTabWidth = S(34);
        int leftPad = S(6);

        _closeBounds = new Rectangle(Width - buttonWidth, 0, buttonWidth, h);
        _maximizeBounds = new Rectangle(_closeBounds.Left - buttonWidth, 0, buttonWidth, h);
        _minimizeBounds = new Rectangle(_maximizeBounds.Left - buttonWidth, 0, buttonWidth, h);

        if (_tabs.Count == 0)
        {
            _newTabBounds = new Rectangle(leftPad, 0, newTabWidth, h);
            return;
        }

        int available = _minimizeBounds.Left - leftPad - newTabWidth - S(4);
        if (available < S(60)) available = S(60);

        int tabWidth = Math.Min(S(MaxTabWidth), available / _tabs.Count);
        tabWidth = Math.Max(S(28), tabWidth);

        int x = leftPad;
        for (int i = 0; i < _tabs.Count; i++)
        {
            _tabBounds.Add(new Rectangle(x, 0, tabWidth, h));
            x += tabWidth;
        }

        _newTabBounds = new Rectangle(Math.Min(x + S(2), _minimizeBounds.Left - newTabWidth),
            0, newTabWidth, h);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        RecomputeLayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RecomputeLayout();
    }

    private Rectangle CloseBoundsOf(Rectangle tab)
    {
        int size = S(18);
        return new Rectangle(tab.Right - size - S(8), (tab.Height - size) / 2, size, size);
    }

    private Rectangle IndicatorBoundsOf(Rectangle tab)
    {
        int size = S(11);
        return new Rectangle(tab.X + S(11), (tab.Height - size) / 2, size, size);
    }

    private bool TabShowsClose(Rectangle tab) => tab.Width >= S(70);

    private bool TabShowsIndicator(Rectangle tab) => tab.Width >= S(56);

    private int TabIndexAt(Point p)
    {
        for (int i = 0; i < _tabBounds.Count; i++)
            if (_tabBounds[i].Contains(p)) return i;
        return -1;
    }

    private int ButtonIndexAt(Point p)
    {
        if (_newTabBounds.Contains(p)) return 0;
        if (_minimizeBounds.Contains(p)) return 1;
        if (_maximizeBounds.Contains(p)) return 2;
        if (_closeBounds.Contains(p)) return 3;
        return -1;
    }

    /// <summary>Zone qui se comporte comme une barre de titre (deplacement de la fenetre).</summary>
    private bool IsCaptionArea(Point p) => TabIndexAt(p) < 0 && ButtonIndexAt(p) < 0;

    // ---------------- Rendu ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.TitleBar);

        for (int i = 0; i < _tabBounds.Count; i++)
            PaintTab(g, i);

        PaintGlyphButton(g, _newTabBounds, Theme.GlyphAdd, _hoverButton == 0, false);
        PaintGlyphButton(g, _minimizeBounds, Theme.GlyphMinimize, _hoverButton == 1, false);
        PaintGlyphButton(g, _maximizeBounds,
            HostMaximized ? Theme.GlyphRestore : Theme.GlyphMaximize, _hoverButton == 2, false);
        PaintGlyphButton(g, _closeBounds, Theme.GlyphClose, _hoverButton == 3, true);

        using var borderPen = new Pen(Theme.Border);
        g.DrawLine(borderPen, 0, Height - 1, Width, Height - 1);
    }

    private void PaintTab(Graphics g, int index)
    {
        var tab = _tabBounds[index];
        var info = _tabs[index];
        bool active = info.Key == ActiveKey;
        bool hover = index == _hoverTab;

        if (active)
        {
            using var path = RoundedTop(tab, S(6));
            using var brush = new SolidBrush(Theme.TabActive);
            g.FillPath(brush, path);
        }
        else if (hover)
        {
            using var path = RoundedTop(tab, S(6));
            using var brush = new SolidBrush(Theme.TabHover);
            g.FillPath(brush, path);
        }
        else if (index > 0 && _tabs[index - 1].Key != ActiveKey && index - 1 != _hoverTab)
        {
            using var pen = new Pen(Theme.Border);
            g.DrawLine(pen, tab.X, S(9), tab.X, Height - S(9));
        }

        // Liseré de couleur: pleine intensite sur l'onglet actif, attenuee sinon.
        // Un onglet sans couleur choisie ne montre le liseré que lorsqu'il est actif.
        if (active || info.Accent.HasValue)
        {
            Color accent = info.Accent ?? Theme.Accent;
            if (!active) accent = Theme.Dim(accent, 0.45);

            using var brush = new SolidBrush(accent);
            g.FillRectangle(brush, tab.X + S(6), 0, tab.Width - S(12), S(2));
        }

        var closeRect = CloseBoundsOf(tab);
        bool showClose = TabShowsClose(tab);

        int textLeft = tab.X + S(12);
        if (info.State != ClaudeState.None && TabShowsIndicator(tab))
        {
            var indicator = IndicatorBoundsOf(tab);
            PaintClaudeIndicator(g, indicator, info.State);
            textLeft = indicator.Right + S(8);
        }

        int textRight = showClose ? closeRect.Left - S(4) : tab.Right - S(8);
        var textRect = Rectangle.FromLTRB(textLeft, 0, Math.Max(textLeft, textRight), tab.Height);

        TextRenderer.DrawText(g, info.Text, Font, textRect,
            active ? Theme.TextActive : Theme.TextInactive,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (!showClose) return;

        bool closeHovered = hover && _hoverTabClose;
        if (closeHovered)
        {
            using var brush = new SolidBrush(Theme.ButtonHover);
            g.FillEllipse(brush, closeRect);
        }

        if (active || hover)
        {
            using var iconFont = new Font(Theme.IconFontName, 7f, FontStyle.Regular, GraphicsUnit.Point);
            TextRenderer.DrawText(g, Theme.GlyphClose, iconFont, closeRect,
                closeHovered ? Theme.TextActive : Theme.TextInactive,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>
    /// Bleu qui tourne quand Claude travaille, orange plein quand il a fini,
    /// rouge avec un point d'exclamation quand il attend une reponse.
    /// </summary>
    private void PaintClaudeIndicator(Graphics g, Rectangle bounds, ClaudeState state)
    {
        if (state == ClaudeState.Waiting)
        {
            using var fill = new SolidBrush(Theme.ClaudeWaiting);
            g.FillEllipse(fill, bounds);

            // Point d'exclamation dessine a la main: a cette taille un glyphe de police
            // rend une bouillie illisible.
            float width = bounds.Width;
            float height = bounds.Height;
            float stroke = Math.Max(1.6f, width * 0.18f);
            float centerX = bounds.X + width / 2f;

            using var ink = new SolidBrush(Color.White);
            g.FillRectangle(ink, centerX - stroke / 2f, bounds.Y + height * 0.22f,
                stroke, height * 0.36f);
            g.FillEllipse(ink, centerX - stroke / 2f, bounds.Y + height * 0.66f,
                stroke, stroke);
            return;
        }

        if (state == ClaudeState.Done)
        {
            using var fill = new SolidBrush(Theme.ClaudeDone);
            g.FillEllipse(fill, bounds);

            using var halo = new Pen(Color.FromArgb(70, Theme.ClaudeDone), S(2));
            var ring = Rectangle.Inflate(bounds, S(2), S(2));
            g.DrawEllipse(halo, ring);
            return;
        }

        if (state != ClaudeState.Busy) return;

        float thickness = Math.Max(1.6f, S(2));
        var arcRect = new RectangleF(
            bounds.X + thickness / 2f, bounds.Y + thickness / 2f,
            bounds.Width - thickness, bounds.Height - thickness);

        using var track = new Pen(Color.FromArgb(55, Theme.ClaudeBusy), thickness);
        g.DrawEllipse(track, arcRect);

        using var pen = new Pen(Theme.ClaudeBusy, thickness)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawArc(pen, arcRect, _spinnerAngle, 110);
    }

    private void PaintGlyphButton(Graphics g, Rectangle bounds, string glyph, bool hovered, bool danger)
    {
        if (hovered)
        {
            using var brush = new SolidBrush(danger ? Theme.CloseHover : Theme.ButtonHover);
            g.FillRectangle(brush, bounds);
        }

        using var iconFont = new Font(Theme.IconFontName, 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        TextRenderer.DrawText(g, glyph, iconFont, bounds,
            hovered ? Theme.TextActive : Theme.TextInactive,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private static GraphicsPath RoundedTop(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
        path.CloseFigure();
        return path;
    }

    // ---------------- Souris ----------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_pressedTab >= 0 && e.Button == MouseButtons.Left && !ClicksSwallowed)
        {
            if (!_reordering &&
                (Math.Abs(e.X - _pressOrigin.X) > S(DragThreshold) ||
                 Math.Abs(e.Y - _pressOrigin.Y) > S(DragThreshold)))
            {
                _reordering = true;
            }

            if (_reordering)
            {
                int target = TabIndexAt(new Point(e.X, Height / 2));
                if (target >= 0 && target != _pressedTab)
                {
                    TabMoved?.Invoke(_pressedTab, target);
                    _pressedTab = target;
                }
                return;
            }
        }

        int tab = TabIndexAt(e.Location);
        bool close = tab >= 0 && CloseBoundsOf(_tabBounds[tab]).Contains(e.Location);
        int button = ButtonIndexAt(e.Location);

        if (tab != _hoverTab || close != _hoverTabClose || button != _hoverButton)
        {
            _hoverTab = tab;
            _hoverTabClose = close;
            _hoverButton = button;
            Invalidate();
        }

        UpdateToolTip(tab);
    }

    private void UpdateToolTip(int tab)
    {
        IntPtr key = tab >= 0 ? _tabs[tab].Key : IntPtr.Zero;
        if (key == _toolTipKey) return;

        _toolTipKey = key;
        if (key == IntPtr.Zero)
        {
            _toolTip.Hide(this);
            _toolTip.SetToolTip(this, string.Empty);
        }
        else
        {
            string text = _tabs[tab].Tooltip;
            _toolTip.SetToolTip(this, string.IsNullOrEmpty(text) ? _tabs[tab].Text : text);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverTab == -1 && _hoverButton == -1 && !_hoverTabClose) return;
        _hoverTab = -1;
        _hoverTabClose = false;
        _hoverButton = -1;
        _toolTipKey = IntPtr.Zero;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        // Le clic qui vient de fermer le menu contextuel ne doit rien declencher.
        if (ClicksSwallowed)
        {
            _swallowClicksUntilUtc = DateTime.MinValue;
            return;
        }

        int tab = TabIndexAt(e.Location);

        if (e.Button == MouseButtons.Middle)
        {
            if (tab >= 0) TabCloseRequested?.Invoke(_tabs[tab].Key);
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            if (tab >= 0) TabContextMenu?.Invoke(_tabs[tab].Key, e.Location);
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (tab >= 0)
        {
            if (TabShowsClose(_tabBounds[tab]) && CloseBoundsOf(_tabBounds[tab]).Contains(e.Location))
            {
                TabCloseRequested?.Invoke(_tabs[tab].Key);
                return;
            }

            _pressedTab = tab;
            _pressOrigin = e.Location;
            _reordering = false;
            TabActivated?.Invoke(_tabs[tab].Key);
            return;
        }

        switch (ButtonIndexAt(e.Location))
        {
            case 0: NewTabRequested?.Invoke(); return;
            case 1: MinimizeRequested?.Invoke(); return;
            case 2: MaximizeToggleRequested?.Invoke(); return;
            case 3: CloseRequested?.Invoke(); return;
        }

        if (IsCaptionArea(e.Location)) CaptionDragStarted?.Invoke();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _pressedTab = -1;
        _reordering = false;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (ClicksSwallowed) return;
        if (e.Button == MouseButtons.Left && IsCaptionArea(e.Location))
            MaximizeToggleRequested?.Invoke();
    }

    protected override void WndProc(ref Message m)
    {
        // Laisse passer les quelques pixels du haut vers la fenetre parent pour
        // que le redimensionnement par le bord superieur reste possible.
        if (m.Msg == Native.Win32.WM_NCHITTEST)
        {
            var screen = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
            var local = PointToClient(screen);
            if (local.Y < S(5) || local.X < S(5) || local.X > Width - S(5))
            {
                m.Result = new IntPtr(Native.Win32.HTTRANSPARENT);
                return;
            }
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _spinner.Dispose();
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
