using System.Diagnostics;
using System.Runtime.InteropServices;
using VSCodeTabs.Core;
using VSCodeTabs.Native;

namespace VSCodeTabs.UI;

public sealed class MainForm : Form
{
    private const int HotkeyPrevTab = 0xA001;
    private const int HotkeyNextTab = 0xA002;

    private readonly AppSettings _settings;
    private readonly WindowScanner _scanner;
    private readonly TabStrip _strip;
    private readonly HostPanel _host;
    private readonly List<TrackedWindow> _windows = new();
    private readonly System.Windows.Forms.Timer _poll;
    private readonly System.Windows.Forms.Timer _debounce;
    private readonly System.Windows.Forms.Timer _claudeTimer;
    private readonly DockMode _mode;

    private ClaudeActivityMonitor? _claude;
    private WinEventHook? _hook;
    private TrackedWindow? _active;

    private ContextMenuStrip? _tabMenu;
    private ToolStripMenuItem? _colorMenu;
    private TrackedWindow? _menuTarget;

    private bool _shuttingDown;
    private bool _initialCaptureDone;
    private bool _elevationWarningShown;
    private FormWindowState _lastWindowState = FormWindowState.Normal;

    public MainForm()
    {
        _settings = AppSettings.Load();
        _scanner = new WindowScanner(_settings);
        _mode = string.Equals(_settings.DockMode, "owned", StringComparison.OrdinalIgnoreCase)
            ? DockMode.Owned
            : DockMode.Child;

        Text = "VSCode Tabs";
        Icon = LoadAppIcon();
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Content;
        MinimumSize = new Size(520, 360);
        ShowInTaskbar = true;

        // Surtout pas de double buffering ici: la fenetre contient des fenetres enfants
        // appartenant a d'autres processus, et le bascullement de buffer repeint par-dessus.
        DoubleBuffered = false;

        _host = new HostPanel();
        _strip = new TabStrip
        {
            MaxTabWidth = _settings.MaxTabWidth,
        };

        _strip.TabActivated += OnTabActivated;
        _strip.TabCloseRequested += OnTabCloseRequested;
        _strip.TabContextMenu += OnTabContextMenu;
        _strip.TabMoved += OnTabMoved;
        _strip.NewTabRequested += OnNewTabRequested;
        _strip.MinimizeRequested += () => WindowState = FormWindowState.Minimized;
        _strip.MaximizeToggleRequested += ToggleMaximize;
        _strip.CloseRequested += Close;
        _strip.CaptionDragStarted += BeginCaptionDrag;

        Controls.Add(_host);
        Controls.Add(_strip);

        ApplyStoredBounds();

        _poll = new System.Windows.Forms.Timer { Interval = Math.Max(500, _settings.PollIntervalMs) };
        _poll.Tick += (_, _) => Rescan(activateNew: false);

        _debounce = new System.Windows.Forms.Timer { Interval = 250 };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Rescan(activateNew: true);
        };

        _claudeTimer = new System.Windows.Forms.Timer { Interval = 300 };
        _claudeTimer.Tick += (_, _) => UpdateClaudeStates();
    }

    /// <summary>
    /// Icone de la fenetre, donc de la barre des taches et d'Alt+Tab. Sans elle, WinForms
    /// pose son icone par defaut et la fenetre parait sans identite.
    /// </summary>
    private static Icon? LoadAppIcon()
    {
        try
        {
            using var stream = typeof(MainForm).Assembly
                .GetManifestResourceStream("VSCodeTabs.app.ico");

            if (stream is not null) return new Icon(stream);
        }
        catch
        {
            // Ressource absente ou illisible: on tente l'icone de l'executable.
        }

        try
        {
            string? path = Environment.ProcessPath;
            return path is null ? null : Icon.ExtractAssociatedIcon(path);
        }
        catch
        {
            return null;
        }
    }

    // ---------------- Geometrie ----------------

    private int StripHeight => (int)Math.Round(_settings.TabStripHeight * DeviceDpi / 96.0);

    /// <summary>Zone reservee a la fenetre amarree, en coordonnees ecran.</summary>
    private Rectangle ContentScreenBounds
    {
        get
        {
            int pad = (int)Math.Round(_settings.ContentPadding * DeviceDpi / 96.0);
            var origin = _host.PointToScreen(new Point(pad, pad));

            return new Rectangle(origin.X, origin.Y,
                Math.Max(0, _host.ClientSize.Width - pad * 2),
                Math.Max(0, _host.ClientSize.Height - pad * 2));
        }
    }

    private void ApplyStoredBounds()
    {
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);

        if (_settings.WindowWidth > 200 && _settings.WindowHeight > 150)
        {
            var candidate = new Rectangle(_settings.WindowX, _settings.WindowY,
                _settings.WindowWidth, _settings.WindowHeight);

            // On ne restaure que si la position tombe encore sur un ecran branche.
            bool visible = Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(candidate));
            Bounds = visible ? candidate : DefaultBounds(work);
        }
        else
        {
            Bounds = DefaultBounds(work);
        }

        if (_settings.WindowMaximized) WindowState = FormWindowState.Maximized;
    }

    private static Rectangle DefaultBounds(Rectangle work) => new(
        work.X + work.Width / 10, work.Y + work.Height / 10,
        work.Width * 8 / 10, work.Height * 8 / 10);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        LayoutChildren();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutChildren();

        if (_lastWindowState == WindowState) return;

        var previous = _lastWindowState;
        _lastWindowState = WindowState;

        // Windows reaffiche toutes les fenetres possedees quand leur proprietaire sort
        // de la barre des taches. Il faut remasquer les onglets inactifs.
        if (previous == FormWindowState.Minimized) ReapplyVisibility();
    }

    /// <summary>Seul l'onglet actif doit etre visible.</summary>
    private void ReapplyVisibility()
    {
        if (_shuttingDown || WindowState == FormWindowState.Minimized) return;

        var bounds = ContentScreenBounds;
        foreach (var window in _windows)
        {
            if (ReferenceEquals(window, _active)) WindowDock.Show(window, bounds);
            else WindowDock.Hide(window);
        }
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        // En mode Owned la fenetre amarree est top-level: elle ne suit pas toute seule.
        LayoutActive();
    }

    private void LayoutChildren()
    {
        if (_strip is null || _host is null) return;

        int h = StripHeight;
        _strip.Bounds = new Rectangle(0, 0, ClientSize.Width, h);
        _host.Bounds = new Rectangle(0, h, ClientSize.Width, Math.Max(0, ClientSize.Height - h));

        _strip.HostMaximized = WindowState == FormWindowState.Maximized;
        LayoutActive();
    }

    private void LayoutActive()
    {
        if (_active is { IsDocked: true }) WindowDock.SetBounds(_active, ContentScreenBounds);
    }

    // ---------------- Cycle de vie ----------------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableDarkTitleBar(Handle);
        Win32.RemoveWindowBorder(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        CaptureExisting();
        _initialCaptureDone = true;

        _hook = new WinEventHook();
        _hook.WindowEvent += OnWindowEvent;

        if (_settings.ClaudeIndicators)
        {
            _claude = new ClaudeActivityMonitor(_settings.ClaudeWaitingTools)
            {
                StaleWindow = TimeSpan.FromMilliseconds(Math.Max(30_000, _settings.ClaudeStaleAfterMs)),
            };

            if (_claude.Available) _claudeTimer.Start();
        }

        _poll.Start();
        RegisterHotkeys();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        FocusActive();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _shuttingDown = true;

        _poll.Stop();
        _debounce.Stop();
        _claudeTimer.Stop();
        _hook?.Dispose();
        _hook = null;
        _claude?.Dispose();
        _claude = null;
        UnregisterHotkeys();

        SaveBounds();
        RestoreAllWindows();

        base.OnFormClosing(e);
    }

    private void SaveBounds()
    {
        bool maximized = WindowState == FormWindowState.Maximized;
        var bounds = maximized ? RestoreBounds : Bounds;

        _settings.WindowMaximized = maximized;
        _settings.WindowX = bounds.X;
        _settings.WindowY = bounds.Y;
        _settings.WindowWidth = bounds.Width;
        _settings.WindowHeight = bounds.Height;

        CaptureTabOrder();
        _settings.Save();
    }

    /// <summary>
    /// Rend toutes les fenetres au bureau. Indispensable: une fenetre amarree qui reste
    /// accrochee a un hote disparu serait invisible ou detruite.
    /// </summary>
    public void RestoreAllWindows()
    {
        foreach (var window in _windows.ToList())
        {
            try { WindowDock.Detach(window); }
            catch { /* on continue, chaque fenetre doit avoir sa chance */ }
        }
        _windows.Clear();
        _active = null;
    }

    // ---------------- Capture ----------------

    private void CaptureExisting()
    {
        foreach (var hwnd in _scanner.FindAll())
            TryCapture(hwnd, activate: false);

        if (_active is null && _windows.Count > 0) SetActive(_windows[0]);
        RefreshTabs();
    }

    private bool TryCapture(IntPtr hwnd, bool activate)
    {
        if (_shuttingDown) return false;
        if (hwnd == Handle || hwnd == _host.Handle || hwnd == _strip.Handle) return false;
        if (_windows.Any(w => w.Handle == hwnd)) return false;

        var window = _scanner.Describe(hwnd);
        if (window is null) return false;

        window.Accent = ResolveAccent(window.Label);

        if (!WindowDock.Attach(window, _host.Handle, _mode))
        {
            WarnAboutElevation();
            return false;
        }

        WindowDock.Hide(window);
        _windows.Insert(OrderedInsertIndex(window), window);
        RefreshTabs();

        if (activate || _active is null) SetActive(window);
        return true;
    }

    private void WarnAboutElevation()
    {
        if (_elevationWarningShown) return;
        _elevationWarningShown = true;

        MessageBox.Show(this,
            "Impossible de capturer cette fenetre.\r\n\r\n" +
            "Cause la plus frequente: VSCode tourne en administrateur alors que VSCode Tabs non. " +
            "Lancez les deux avec le meme niveau de privileges.",
            "VSCode Tabs", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void Rescan(bool activateNew)
    {
        if (_shuttingDown || !_initialCaptureDone) return;

        Prune();

        if (_settings.AutoCapture)
        {
            foreach (var hwnd in _scanner.FindAll())
            {
                bool isNew = TryCapture(hwnd, activate: activateNew);
                if (isNew && activateNew) Activate();
            }
        }

        RefreshTitles();

        // En mode Owned l'utilisateur peut deplacer la fenetre par la barre de titre
        // de VSCode: on la ramene a sa place.
        if (_active is { IsDocked: true } && WindowState != FormWindowState.Minimized)
        {
            var bounds = ContentScreenBounds;
            if (WindowDock.NeedsReposition(_active, bounds)) WindowDock.SetBounds(_active, bounds);
        }
    }

    /// <summary>Retire les onglets dont la fenetre est morte ou nous a echappe.</summary>
    private void Prune()
    {
        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            var window = _windows[i];

            bool lost = !window.IsAlive;
            if (!lost && window.Mode == DockMode.Child)
                lost = Win32.GetParent(window.Handle) != _host.Handle;
            if (!lost && window.Mode == DockMode.Owned)
                lost = Win32.GetStyle(window.Handle, Win32.GWLP_HWNDPARENT) != Handle.ToInt64();

            if (lost) RemoveWindow(window, detach: false);
        }
    }

    private void RefreshTitles()
    {
        bool changed = false;

        foreach (var window in _windows)
        {
            if (!window.IsAlive) continue;

            string title = Win32.GetWindowTextOf(window.Handle);
            if (title == window.Title) continue;

            window.Title = title;
            window.Label = TrackedWindow.BuildLabel(title, _settings.TitleSuffixes);
            window.Accent = ResolveAccent(window.Label);
            changed = true;
        }

        if (changed) RefreshTabs();
    }

    private void RemoveWindow(TrackedWindow window, bool detach)
    {
        int index = _windows.IndexOf(window);
        if (index < 0) return;

        _windows.RemoveAt(index);
        if (detach) WindowDock.Detach(window);
        else window.IsDocked = false;

        if (_active == window)
        {
            _active = null;
            if (_windows.Count > 0)
                SetActive(_windows[Math.Min(index, _windows.Count - 1)]);
            else
                _strip.ActiveKey = IntPtr.Zero;
        }

        RefreshTabs();
    }

    private void SetActive(TrackedWindow window)
    {
        if (_active == window)
        {
            LayoutActive();
            AcknowledgeClaude(window);
            return;
        }

        var previous = _active;
        _active = window;
        _strip.ActiveKey = window.Handle;

        WindowDock.Show(window, ContentScreenBounds);
        if (previous is not null) WindowDock.Hide(previous);

        AcknowledgeClaude(window);
        RefreshTabs();
        FocusActive();
    }

    private void FocusActive()
    {
        if (_active is { IsDocked: true, IsAlive: true })
            WindowDock.FocusChild(_active.Handle);
    }

    private void RefreshTabs()
    {
        var tabs = _windows.Select(w => new TabInfo
        {
            Key = w.Handle,
            Text = w.Label,
            Tooltip = w.Title,
            State = w.ClaudeState,
            Accent = w.Accent,
        }).ToList();

        _strip.SetTabs(tabs);
        _host.ShowEmptyMessage = _windows.Count == 0;
    }

    // ---------------- Activite Claude Code ----------------

    private void UpdateClaudeStates()
    {
        if (_claude is null || _shuttingDown || _windows.Count == 0) return;

        var snapshot = _claude.Snapshot();
        var next = _windows.ToDictionary(w => w, _ => ClaudeState.None);

        foreach (var (slug, state) in snapshot)
        {
            if (state == ClaudeState.None) continue;

            // Plusieurs projets peuvent avoir un nom qui matche la fin du meme slug:
            // le nom le plus long est le bon.
            var match = _windows
                .Where(w => ProjectSlug.Matches(slug, w.EncodedLabel))
                .OrderByDescending(w => w.EncodedLabel.Length)
                .FirstOrDefault();

            if (match is null) continue;
            match.ClaudeSlug = slug;

            // On ne notifie jamais l'onglet qu'on est en train de regarder.
            if (ReferenceEquals(match, _active))
            {
                // Une question posee dans l'onglet actif est deja sous les yeux: on
                // n'acquitte rien, l'etat reapparaitra si on part voir ailleurs.
                if (state == ClaudeState.Waiting) continue;

                if (state == ClaudeState.Done)
                {
                    _claude.Acknowledge(slug);
                    continue;
                }
            }

            next[match] = state;
        }

        bool changed = false;
        foreach (var (window, state) in next)
        {
            if (window.ClaudeState == state) continue;
            window.ClaudeState = state;
            changed = true;
        }

        if (changed) RefreshTabs();
    }

    /// <summary>Consulter un onglet efface sa pastille orange.</summary>
    private void AcknowledgeClaude(TrackedWindow window)
    {
        if (window.ClaudeState != ClaudeState.Done) return;

        if (_claude is not null && window.ClaudeSlug is { } slug) _claude.Acknowledge(slug);
        window.ClaudeState = ClaudeState.None;
    }

    // ---------------- Evenements systeme ----------------

    private void OnWindowEvent(uint eventType, IntPtr hwnd)
    {
        if (_shuttingDown || !_initialCaptureDone) return;

        if (InvokeRequired)
        {
            BeginInvoke(() => OnWindowEvent(eventType, hwnd));
            return;
        }

        switch (eventType)
        {
            case Win32.EVENT_OBJECT_DESTROY:
            {
                var dead = _windows.FirstOrDefault(w => w.Handle == hwnd);
                if (dead is not null) RemoveWindow(dead, detach: false);
                break;
            }

            case Win32.EVENT_OBJECT_NAMECHANGE:
            {
                var tracked = _windows.FirstOrDefault(w => w.Handle == hwnd);
                if (tracked is null) break;

                string title = Win32.GetWindowTextOf(hwnd);
                if (title == tracked.Title) break;

                tracked.Title = title;
                tracked.Label = TrackedWindow.BuildLabel(title, _settings.TitleSuffixes);
                tracked.Accent = ResolveAccent(tracked.Label);
                RefreshTabs();
                break;
            }

            case Win32.EVENT_OBJECT_CREATE:
            case Win32.EVENT_OBJECT_SHOW:
            {
                // La fenetre n'a souvent ni titre ni taille finale a cet instant:
                // on laisse retomber la poussiere avant de rescanner.
                if (_settings.AutoCapture && !_windows.Any(w => w.Handle == hwnd))
                {
                    _debounce.Stop();
                    _debounce.Start();
                }
                break;
            }
        }
    }

    // ---------------- Interactions barre d'onglets ----------------

    private void OnTabActivated(IntPtr key)
    {
        var window = _windows.FirstOrDefault(w => w.Handle == key);
        if (window is not null) SetActive(window);
    }

    private void OnTabCloseRequested(IntPtr key)
    {
        var window = _windows.FirstOrDefault(w => w.Handle == key);
        if (window is null) return;

        // On demande la fermeture a VSCode: il gerera lui-meme ses fichiers non sauvegardes.
        WindowDock.RequestClose(window);
    }

    private void OnTabMoved(int from, int to)
    {
        if (from < 0 || from >= _windows.Count || to < 0 || to >= _windows.Count) return;

        var window = _windows[from];
        _windows.RemoveAt(from);
        _windows.Insert(to, window);
        RefreshTabs();
        SaveTabOrder();
    }

    // ---------------- Ordre des onglets ----------------

    private int RankOf(string label) =>
        _settings.TabOrder.FindIndex(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Place une fenetre nouvellement capturee a son rang memorise. Les fenetres sont
    /// decouvertes dans un ordre arbitraire, il faut donc inserer et pas ajouter.
    /// </summary>
    private int OrderedInsertIndex(TrackedWindow window)
    {
        int rank = RankOf(window.Label);
        if (rank < 0) return _windows.Count; // projet inconnu: a la fin

        for (int i = 0; i < _windows.Count; i++)
        {
            int other = RankOf(_windows[i].Label);
            if (other < 0 || other > rank) return i;
        }

        return _windows.Count;
    }

    /// <summary>
    /// Met a jour l'ordre memorise sans l'ecraser quand rien n'est capture.
    /// Retourne vrai si quelque chose a change.
    /// </summary>
    private bool CaptureTabOrder()
    {
        var order = _windows
            .Select(w => w.Label)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (order.Count == 0) return false; // rien de capture: on ne veut pas effacer la memoire

        // Les projets connus mais actuellement fermes restent en reserve derriere,
        // pour qu'une reouverture retrouve un rang plutot que de tomber au hasard.
        foreach (string known in _settings.TabOrder)
        {
            if (!order.Any(l => string.Equals(l, known, StringComparison.OrdinalIgnoreCase)))
                order.Add(known);
        }

        int limit = Math.Max(_windows.Count, Math.Max(1, _settings.TabOrderMemory));
        _settings.TabOrder = order.Take(limit).ToList();
        return true;
    }

    private void SaveTabOrder()
    {
        if (CaptureTabOrder()) _settings.Save();
    }

    // ---------------- Menu contextuel ----------------

    private void OnTabContextMenu(IntPtr key, Point location)
    {
        var window = _windows.FirstOrDefault(w => w.Handle == key);
        if (window is null) return;

        _menuTarget = window;
        EnsureTabMenu();
        SyncColorMenu(window);
        _tabMenu!.Show(_strip, location);
    }

    /// <summary>
    /// Le menu est construit une seule fois et jamais liberé a la fermeture: le detruire
    /// dans son propre evenement Closed provoquait le declenchement du mauvais item quand
    /// on cliquait ailleurs pour le refermer.
    /// </summary>
    private void EnsureTabMenu()
    {
        if (_tabMenu is not null) return;

        _tabMenu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = Theme.TitleBar,
            ForeColor = Theme.TextActive,
            ShowImageMargin = true,
        };

        _colorMenu = new ToolStripMenuItem("Couleur de l'onglet");
        _tabMenu.Items.Add(_colorMenu);
        _tabMenu.Items.Add(new ToolStripSeparator());
        _tabMenu.Items.Add("Detacher en fenetre separee", null, (_, _) =>
        {
            if (_menuTarget is not null) RemoveWindow(_menuTarget, detach: true);
        });
        _tabMenu.Items.Add("Fermer les autres onglets", null, (_, _) =>
        {
            if (_menuTarget is null) return;
            foreach (var other in _windows.Where(w => w != _menuTarget).ToList())
                WindowDock.RequestClose(other);
        });
        _tabMenu.Items.Add(new ToolStripSeparator());
        _tabMenu.Items.Add("Fermer l'onglet", null, (_, _) =>
        {
            if (_menuTarget is not null) WindowDock.RequestClose(_menuTarget);
        });

        // Un clic hors du menu doit uniquement le refermer, sans reordonner ni activer
        // l'onglet qui se trouve dessous.
        _tabMenu.Closed += (_, _) =>
        {
            _menuTarget = null;
            _strip.SwallowNextClicks();
        };
    }

    private void SyncColorMenu(TrackedWindow window)
    {
        if (_colorMenu is null) return;

        foreach (ToolStripItem item in _colorMenu.DropDownItems) item.Image?.Dispose();
        _colorMenu.DropDownItems.Clear();

        foreach (var (name, value) in Theme.TabPalette)
        {
            bool selected = window.Accent.HasValue && window.Accent.Value.ToArgb() == value.ToArgb();
            var item = new ToolStripMenuItem(name, ColorSwatch.Create(value, selected),
                (_, _) => ApplyAccent(window, value));
            _colorMenu.DropDownItems.Add(item);
        }

        _colorMenu.DropDownItems.Add(new ToolStripSeparator());

        _colorMenu.DropDownItems.Add(new ToolStripMenuItem("Personnalisee...", null,
            (_, _) => PickCustomColor(window)));

        _colorMenu.DropDownItems.Add(new ToolStripMenuItem("Aucune",
            ColorSwatch.Create(Color.Empty, !window.Accent.HasValue),
            (_, _) => ApplyAccent(window, null)));
    }

    private void PickCustomColor(TrackedWindow window)
    {
        using var dialog = new ColorDialog
        {
            Color = window.Accent ?? Theme.Accent,
            FullOpen = true,
            AnyColor = true,
        };

        if (dialog.ShowDialog(this) == DialogResult.OK) ApplyAccent(window, dialog.Color);
    }

    private void ApplyAccent(TrackedWindow window, Color? color)
    {
        window.Accent = color;

        // La couleur est memorisee par nom de projet: elle survit a la fermeture de la fenetre.
        if (color is { } value) _settings.TabColors[window.Label] = ColorTranslator.ToHtml(value);
        else _settings.TabColors.Remove(window.Label);

        _settings.Save();
        RefreshTabs();
    }

    private Color? ResolveAccent(string label)
    {
        if (string.IsNullOrEmpty(label)) return null;
        if (!_settings.TabColors.TryGetValue(label, out string? hex)) return null;

        try { return ColorTranslator.FromHtml(hex); }
        catch { return null; }
    }

    // ---------------- Nouvelle fenetre ----------------

    private void OnNewTabRequested() => LaunchEditor();

    /// <summary>Ouvre une fenetre VSCode vide, capturee automatiquement dans la foulee.</summary>
    private void LaunchEditor()
    {
        try
        {
            Process.Start(BuildLaunchInfo(_settings.NewWindowCommand));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Impossible de lancer la commande \"{_settings.NewWindowCommand}\".\r\n\r\n{ex.Message}\r\n\r\n" +
                "Verifiez que la commande est dans le PATH, ou changez NewWindowCommand dans settings.json.",
                "VSCode Tabs", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Resout la commande dans le PATH et construit le lancement.
    /// Les arguments passent par ArgumentList: assembler une ligne de commande a la main
    /// pour cmd.exe demande un niveau d'echappement que le shell remange silencieusement.
    /// </summary>
    private static ProcessStartInfo BuildLaunchInfo(string command)
    {
        string? executable = ResolveExecutable(command);

        ProcessStartInfo psi;

        if (executable is null)
        {
            // Introuvable dans le PATH: on laisse le shell tenter sa chance.
            psi = new ProcessStartInfo("cmd.exe");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command);
        }
        else if (executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                 executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            // Un script de commandes ne se lance qu'a travers cmd.exe.
            psi = new ProcessStartInfo("cmd.exe");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(executable);
        }
        else
        {
            psi = new ProcessStartInfo(executable);
        }

        psi.ArgumentList.Add("-n"); // nouvelle fenetre vide
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WindowStyle = ProcessWindowStyle.Hidden;
        return psi;
    }

    private static string? ResolveExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        if (Path.IsPathRooted(command)) return File.Exists(command) ? command : null;

        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"'))
            .Where(d => d.Length > 0);

        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);

        foreach (string directory in directories)
        {
            foreach (string candidate in Candidates(directory, command, extensions))
            {
                try
                {
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                    // Entree de PATH invalide, on passe a la suivante.
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> Candidates(string directory, string command, string[] extensions)
    {
        string? direct = null;
        try { direct = Path.Combine(directory, command); } catch { }

        if (direct is not null && Path.HasExtension(command)) yield return direct;

        foreach (string extension in extensions)
        {
            string? path = null;
            try { path = Path.Combine(directory, command + extension); } catch { }
            if (path is not null) yield return path;
        }

        if (direct is not null && !Path.HasExtension(command)) yield return direct;
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;

        _strip.HostMaximized = WindowState == FormWindowState.Maximized;
        _strip.Invalidate();
    }

    private void BeginCaptionDrag()
    {
        // Delegue le deplacement au systeme: on garde Aero Snap et le double clic natif.
        Win32.ReleaseCapture();
        Win32.SendMessageW(Handle, Win32.WM_NCLBUTTONDOWN, new IntPtr(Win32.HTCAPTION), IntPtr.Zero);
    }

    // ---------------- Raccourcis globaux ----------------

    private void RegisterHotkeys()
    {
        if (!_settings.GlobalHotkeys) return;

        uint mods = Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT;
        Win32.RegisterHotKey(Handle, HotkeyPrevTab, mods, Win32.VK_PRIOR);
        Win32.RegisterHotKey(Handle, HotkeyNextTab, mods, Win32.VK_NEXT);
    }

    private void UnregisterHotkeys()
    {
        Win32.UnregisterHotKey(Handle, HotkeyPrevTab);
        Win32.UnregisterHotKey(Handle, HotkeyNextTab);
    }

    private void CycleTab(int direction)
    {
        if (_windows.Count < 2 || _active is null) return;

        int index = _windows.IndexOf(_active);
        if (index < 0) return;

        int next = (index + direction + _windows.Count) % _windows.Count;
        SetActive(_windows[next]);
        Activate();
    }

    // ---------------- Fenetre sans bordure ----------------

    private int ResizeBorder => (int)Math.Round(6 * DeviceDpi / 96.0);

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case Win32.WM_NCHITTEST when WindowState != FormWindowState.Maximized:
            {
                base.WndProc(ref m);
                if (m.Result.ToInt32() != Win32.HTCLIENT) return;

                var screen = new Point(
                    unchecked((short)(long)m.LParam),
                    unchecked((short)((long)m.LParam >> 16)));
                var p = PointToClient(screen);

                int b = ResizeBorder;
                bool left = p.X < b;
                bool right = p.X >= ClientSize.Width - b;
                bool top = p.Y < b;
                bool bottom = p.Y >= ClientSize.Height - b;

                int hit = (top, bottom, left, right) switch
                {
                    (true, _, true, _) => Win32.HTTOPLEFT,
                    (true, _, _, true) => Win32.HTTOPRIGHT,
                    (_, true, true, _) => Win32.HTBOTTOMLEFT,
                    (_, true, _, true) => Win32.HTBOTTOMRIGHT,
                    (true, _, _, _) => Win32.HTTOP,
                    (_, true, _, _) => Win32.HTBOTTOM,
                    (_, _, true, _) => Win32.HTLEFT,
                    (_, _, _, true) => Win32.HTRIGHT,
                    _ => Win32.HTCLIENT,
                };

                m.Result = new IntPtr(hit);
                return;
            }

            case Win32.WM_GETMINMAXINFO:
                AdjustMaximizedBounds(ref m);
                return;

            case Win32.WM_HOTKEY:
            {
                int id = m.WParam.ToInt32();
                if (id == HotkeyPrevTab) { CycleTab(-1); return; }
                if (id == HotkeyNextTab) { CycleTab(+1); return; }
                break;
            }
        }

        base.WndProc(ref m);
    }

    /// <summary>
    /// Sans bordure, une fenetre maximisee recouvre la barre des taches.
    /// On la contraint a la zone de travail du moniteur courant.
    /// </summary>
    private void AdjustMaximizedBounds(ref Message m)
    {
        var mmi = Marshal.PtrToStructure<Win32.MINMAXINFO>(m.LParam);
        IntPtr monitor = Win32.MonitorFromWindow(Handle, Win32.MONITOR_DEFAULTTONEAREST);

        var info = Win32.MONITORINFO.Create();
        if (Win32.GetMonitorInfoW(monitor, ref info))
        {
            mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
            mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
            mmi.ptMaxSize.X = info.rcWork.Width;
            mmi.ptMaxSize.Y = info.rcWork.Height;
            mmi.ptMinTrackSize.X = MinimumSize.Width;
            mmi.ptMinTrackSize.Y = MinimumSize.Height;
            Marshal.StructureToPtr(mmi, m.LParam, false);
        }

        m.Result = IntPtr.Zero;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _poll.Dispose();
            _debounce.Dispose();
            _claudeTimer.Dispose();
            _hook?.Dispose();
            _claude?.Dispose();
            _tabMenu?.Dispose();
        }
        base.Dispose(disposing);
    }
}
