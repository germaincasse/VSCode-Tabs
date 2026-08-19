using System.Diagnostics;
using VSCodeTabs.Core;
using VSCodeTabs.Native;

namespace DockSmokeTest;

/// <summary>
/// Test d'integration du coeur de VSCode Tabs, sur des fenetres creees par le test lui-meme.
/// Aucune fenetre de l'utilisateur n'est touchee.
///
/// Le meme executable joue les deux roles: lance avec --target il affiche une fenetre
/// bidon et attend, sinon il se relance en mode cible puis tente de l'amarrer.
/// </summary>
internal static class Program
{
    private static readonly List<string> Failures = new();
    private static readonly List<string> Passed = new();

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (args.Contains("--target")) return RunTarget();
        return RunHost();
    }

    // ---------------- Processus cible ----------------

    private static int RunTarget()
    {
        var form = new Form
        {
            Text = "smoke.cs - projet-de-test - Visual Studio Code",
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(120, 120, 640, 420),
            BackColor = Color.FromArgb(30, 80, 140),
        };

        form.Controls.Add(new Label
        {
            Text = "Fenetre cible du test. Elle doit survivre a la capture et au detachement.",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
        });

        Application.Run(form);
        return 0;
    }

    // ---------------- Processus hote ----------------

    private static int RunHost()
    {
        // Les listes sont REMPLACEES, pas completees: sans ca le scanner verrait les vraies
        // fenetres VSCode de la machine et le test irait les capturer.
        var settings = new AppSettings
        {
            ProcessNames = new List<string> { "DockSmokeTest" },
            WindowClassPrefixes = new List<string> { "WindowsForms10" },
        };

        CheckLabelParsing(settings);
        CheckSlugMatching();

        Process? target = null;
        var host = new Form
        {
            Text = "Hote du test",
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(900, 120, 900, 620),
        };

        host.Shown += (_, _) =>
        {
            try
            {
                target = StartTarget();

                // Le mode par defaut.
                RunDockScenario(settings, host, target, DockMode.Child);

                // Le mode alternatif, qui ne touche a aucun style.
                RunDockScenario(settings, host, target, DockMode.Owned);
            }
            catch (Exception ex)
            {
                Failures.Add($"exception inattendue: {ex}");
            }
            finally
            {
                host.Close();
            }
        };

        Application.Run(host);

        // La cible doit toujours etre vivante: c'est la garantie qu'on ne detruit pas
        // les fenetres qu'on emprunte.
        if (target is { HasExited: false })
        {
            Passed.Add("la fenetre cible a survecu a tout le scenario");
            try { target.Kill(); target.WaitForExit(3000); } catch { }
        }
        else
        {
            Failures.Add("la fenetre cible est morte pendant le scenario");
        }

        return Report();
    }

    private static Process StartTarget()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("chemin executable inconnu");

        var process = Process.Start(new ProcessStartInfo(exe, "--target") { UseShellExecute = false })
                      ?? throw new InvalidOperationException("lancement de la cible impossible");

        // On attend que la fenetre existe vraiment avant de continuer.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero) break;
            Pump(100);
        }

        Pump(400);
        return process;
    }

    private static void RunDockScenario(AppSettings settings, Form host, Process target, DockMode mode)
    {
        string tag = mode == DockMode.Owned ? "[owned]" : "[child]";
        var scanner = new WindowScanner(settings);

        var handles = scanner.FindAll();

        // Garde-fou: on ne manipule que des fenetres du processus qu'on a lance nous-memes.
        var window = handles
            .Select(scanner.Describe)
            .FirstOrDefault(w => w is not null && w.ProcessId == (uint)target.Id);

        Assert(window is not null, $"{tag} la fenetre cible est identifiee par son pid");
        if (window is null) return;

        Assert(window.Label == "projet-de-test",
            $"{tag} le libelle extrait est le nom du projet (obtenu: {window.Label})");

        long styleBefore = Win32.GetStyle(window.Handle, Win32.GWL_STYLE);
        long exStyleBefore = Win32.GetStyle(window.Handle, Win32.GWL_EXSTYLE);

        // ---- Capture ----
        bool attached = WindowDock.Attach(window, host.Handle, mode);
        Assert(attached, $"{tag} Attach reussit");
        if (!attached) return;

        Pump(300);

        long styleAfter = Win32.GetStyle(window.Handle, Win32.GWL_STYLE);

        if (mode == DockMode.Owned)
        {
            Assert(Win32.GetStyle(window.Handle, Win32.GWLP_HWNDPARENT) == host.Handle.ToInt64(),
                $"{tag} l'hote est devenu le proprietaire de la fenetre");
            Assert(Win32.GetParent(window.Handle) == IntPtr.Zero,
                $"{tag} la fenetre reste top-level");

            // Le point critique: Chromium a besoin de ses styles de cadre intacts.
            // WS_VISIBLE est exclu de la comparaison, la fenetre etant masquee pendant l'amarrage.
            const long visible = Win32.WS_VISIBLE;
            Assert((styleAfter | visible) == (styleBefore | visible),
                $"{tag} aucun style de cadre n'est touche (avant 0x{styleBefore:X}, apres 0x{styleAfter:X})");
            Assert((Win32.GetStyle(window.Handle, Win32.GWL_EXSTYLE) & Win32.WS_EX_APPWINDOW) == 0,
                $"{tag} la fenetre sort de la barre des taches");
        }
        else
        {
            Assert(Win32.GetParent(window.Handle) == host.Handle,
                $"{tag} la fenetre est bien enfant de l'hote");
            Assert((styleAfter & Win32.WS_CHILD) != 0, $"{tag} WS_CHILD est pose");
            Assert((styleAfter & Win32.WS_POPUP) == 0, $"{tag} WS_POPUP est retire");

            // Chromium a besoin de ces styles pour son calcul de zone cliente: les retirer
            // renvoyait les menus File/Edit derriere le contenu de l'editeur.
            Assert((styleAfter & Win32.WS_CAPTION) == (styleBefore & Win32.WS_CAPTION),
                $"{tag} WS_CAPTION est preserve");
            Assert((styleAfter & Win32.WS_THICKFRAME) == (styleBefore & Win32.WS_THICKFRAME),
                $"{tag} WS_THICKFRAME est preserve");
            Assert(Win32.GetStyle(window.Handle, Win32.GWL_EXSTYLE) == exStyleBefore,
                $"{tag} aucun style etendu n'est touche");
        }

        // ---- Controle de la geometrie, exprimee en coordonnees ecran ----
        var origin = host.PointToScreen(new Point(0, 40));
        var wanted = new Rectangle(origin.X, origin.Y, 700, 480);

        WindowDock.Show(window, wanted);
        Pump(300);

        Win32.GetWindowRect(window.Handle, out var screenRect);
        var actual = screenRect.ToRectangle();
        Assert(actual == wanted, $"{tag} la geometrie imposee est respectee (voulu {wanted}, obtenu {actual})");
        Assert(!WindowDock.NeedsReposition(window, wanted), $"{tag} aucune derive detectee");

        // Une fenetre deplacee par l'utilisateur doit etre reperee comme ayant derive.
        Win32.SetWindowPos(window.Handle, IntPtr.Zero, wanted.X + 60, wanted.Y + 60, 0, 0,
            Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        Pump(200);
        Assert(WindowDock.NeedsReposition(window, wanted), $"{tag} une derive de position est detectee");
        WindowDock.SetBounds(window, wanted);
        Pump(200);
        Assert(!WindowDock.NeedsReposition(window, wanted), $"{tag} la fenetre est ramenee a sa place");

        // ---- Masquage / affichage ----
        WindowDock.Hide(window);
        Pump(200);
        Assert(!Win32.IsWindowVisible(window.Handle), $"{tag} Hide masque la fenetre amarree");

        WindowDock.Show(window, wanted);
        Pump(200);
        Assert(Win32.IsWindowVisible(window.Handle), $"{tag} Show reaffiche la fenetre amarree");

        // ---- Restitution ----
        WindowDock.Detach(window);
        Pump(400);

        Assert(window.IsAlive, $"{tag} la fenetre existe toujours apres detachement");
        Assert(Win32.GetParent(window.Handle) == IntPtr.Zero, $"{tag} la fenetre est top-level");
        Assert(Win32.GetStyle(window.Handle, Win32.GWLP_HWNDPARENT) == 0,
            $"{tag} la fenetre n'a plus de proprietaire");

        long styleRestored = Win32.GetStyle(window.Handle, Win32.GWL_STYLE);
        long exStyleRestored = Win32.GetStyle(window.Handle, Win32.GWL_EXSTYLE);
        Assert(styleRestored == styleBefore,
            $"{tag} les styles d'origine sont restaures (avant 0x{styleBefore:X}, apres 0x{styleRestored:X})");
        Assert(exStyleRestored == exStyleBefore,
            $"{tag} les styles etendus sont restaures (avant 0x{exStyleBefore:X}, apres 0x{exStyleRestored:X})");
        Assert(Win32.IsWindowVisible(window.Handle), $"{tag} la fenetre rendue est visible");
    }

    private static void CheckLabelParsing(AppSettings settings)
    {
        var cases = new (string Title, string Expected)[]
        {
            ("index.ts - mon-projet - Visual Studio Code", "mon-projet"),
            ("● index.ts - mon-projet - Visual Studio Code", "mon-projet"),
            ("mon-projet - Visual Studio Code", "mon-projet"),
            ("Untitled-1 - Visual Studio Code", "Untitled-1"),
            ("main.gd - Eldritch-Break - Visual Studio Code", "Eldritch-Break"),
        };

        foreach (var (title, expected) in cases)
        {
            string actual = TrackedWindow.BuildLabel(title, settings.TitleSuffixes);
            Assert(actual == expected, $"titre \"{title}\" donne \"{expected}\" (obtenu: \"{actual}\")");
        }
    }

    /// <summary>
    /// Correspondance entre un onglet et un dossier de session Claude Code.
    /// </summary>
    private static void CheckSlugMatching()
    {
        const string slug = "c--Users-germa-Documents-GitHub-vscode-multiple-projects-extension";
        Assert(ProjectSlug.Encode("vscode multiple projects extension") == "vscode-multiple-projects-extension",
            "l'encodage d'un nom de projet reproduit celui de Claude Code");
        Assert(ProjectSlug.Matches(slug, ProjectSlug.Encode("vscode multiple projects extension")),
            "le slug de session est associe au bon onglet");
        Assert(!ProjectSlug.Matches(slug, ProjectSlug.Encode("autre chose")),
            "un nom de projet etranger ne matche pas");
        Assert(!ProjectSlug.Matches("c--Users-germa-Downloads-runout-poker", ProjectSlug.Encode("out poker")),
            "une correspondance qui ne tombe pas sur une frontiere de tiret est rejetee");
        Assert(ProjectSlug.Matches("c--Users-germa-Documents-GitHub-Eldritch-Break-Eldritch-Break",
                ProjectSlug.Encode("Eldritch-Break")),
            "un nom de projet contenant un tiret est reconnu");

        // Ambiguite assumee: l'encodage remplace espaces et separateurs par le meme tiret,
        // donc "poker" est un suffixe legitime de "runout-poker". MainForm tranche en
        // gardant le nom d'onglet le plus long parmi les candidats.
        Assert(ProjectSlug.Matches("c--Users-germa-Downloads-runout-poker", ProjectSlug.Encode("poker")),
            "l'ambiguite des tirets est connue et documentee");
    }

    // ---------------- Utilitaires ----------------

    /// <summary>Fait tourner la boucle de messages: sans ca, rien ne s'amarre.</summary>
    private static void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static void Assert(bool condition, string description)
    {
        if (condition) Passed.Add(description);
        else Failures.Add(description);
    }

    private static int Report()
    {
        foreach (var line in Passed) Console.WriteLine($"  OK    {line}");
        foreach (var line in Failures) Console.WriteLine($"  ECHEC {line}");

        Console.WriteLine();
        Console.WriteLine($"{Passed.Count} verifications passees, {Failures.Count} en echec.");
        return Failures.Count == 0 ? 0 : 1;
    }
}
