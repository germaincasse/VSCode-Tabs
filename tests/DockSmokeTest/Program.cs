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
        CheckClaudeStateMachine();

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

            // Aucune barre de titre ni poignee de redimensionnement ne doit apparaitre
            // a l'interieur du conteneur.
            Assert((styleAfter & Win32.WS_CAPTION) == 0, $"{tag} la barre de titre est retiree");
            Assert((styleAfter & Win32.WS_THICKFRAME) == 0,
                $"{tag} les poignees de redimensionnement sont retirees");
            Assert((styleAfter & Win32.WS_BORDER) == 0, $"{tag} la bordure est retiree");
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

    /// <summary>
    /// Machine a etats des pastilles Claude Code, sur un faux dossier de sessions.
    /// Couvre les deux pieges: notifier un projet qu'on vient d'ouvrir, et conclure
    /// qu'un tour est fini parce que plus rien ne s'ecrit pendant quelques secondes.
    /// </summary>
    private static void CheckClaudeStateMachine()
    {
        const string slug = "c--faux-projets-mon-projet";
        string root = Path.Combine(Path.GetTempPath(), "VSCodeTabsTest-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(root, slug, "session.jsonl");
        string waitingRoot = Path.Combine(root, "waiting-flags");

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        // Session precedente, terminee normalement.
        File.WriteAllText(file, AssistantFinalAnswer() + "\n");

        using var monitor = new ClaudeActivityMonitor(
            rootOverride: root, waitingRootOverride: waitingRoot);

        Assert(monitor.Available, "[claude] le moniteur demarre sur la racine de test");

        // Ouverture du projet: VSCode et l'extension touchent le transcript sans que
        // Claude ne travaille. Aucune pastille ne doit apparaitre.
        Append(monitor, file, Metadata("ai-title"));
        Assert(StateOf(monitor, slug) == ClaudeState.None,
            "[claude] un projet qu'on vient d'ouvrir ne notifie pas");

        // Claude lance un outil.
        Append(monitor, file, AssistantToolUse());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] un appel d'outil passe l'onglet en actif");

        // Outil long ou longue reflexion: plus rien ne s'ecrit pendant plusieurs secondes.
        Pump(2500);
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] un silence prolonge ne conclut pas que le tour est fini");

        // Resultat d'outil puis reflexion: toujours en cours.
        Append(monitor, file, UserToolResult());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] un resultat d'outil garde l'onglet en actif");

        Append(monitor, file, AssistantThinking());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] un bloc thinking seul garde l'onglet en actif");

        // Le piege signale a l'usage: Claude ecrit une phrase avant d'appeler un outil.
        // Cette entree porte un bloc "text" mais stop_reason=tool_use, le tour continue.
        Append(monitor, file, AssistantInterimText());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] un texte intermediaire avant un outil ne termine pas le tour");

        Append(monitor, file, AssistantToolUse());
        Append(monitor, file, UserToolResult());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] la pastille ne clignote pas pendant un enchainement d'outils");

        // Reponse en cours de streaming: stop_reason pas encore connu.
        Append(monitor, file, AssistantStreaming());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] une reponse en cours de streaming reste active");

        // Reponse finale: le tour est fini.
        Append(monitor, file, AssistantFinalAnswer());
        Assert(StateOf(monitor, slug) == ClaudeState.Done,
            "[claude] la reponse finale declenche la notification");

        monitor.Acknowledge(slug);
        Assert(StateOf(monitor, slug) == ClaudeState.None,
            "[claude] consulter l'onglet efface la notification");

        // Une notification effacee ne revient pas toute seule.
        Append(monitor, file, Metadata("file-history-snapshot"));
        Assert(StateOf(monitor, slug) == ClaudeState.None,
            "[claude] une ecriture technique ne fait pas revenir la notification");

        // ---- Action attendue ----

        // Claude pose une question via un outil interactif: la main revient a l'utilisateur.
        Append(monitor, file, AssistantToolCall("AskUserQuestion"));
        Assert(StateOf(monitor, slug) == ClaudeState.Waiting,
            "[claude] une question posee via AskUserQuestion demande une action");

        // La reponse arrive: le tour reprend.
        Append(monitor, file, UserToolResult());
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] repondre a la question relance le tour");

        // Un outil ordinaire ne demande evidemment aucune action.
        Append(monitor, file, AssistantToolCall("Bash"));
        Assert(StateOf(monitor, slug) == ClaudeState.Busy,
            "[claude] un outil ordinaire ne demande pas d'action");

        Append(monitor, file, AssistantFinalAnswer());

        // Demande de permission: rien n'est ecrit dans le transcript tant qu'elle n'est
        // pas tranchee. C'est le hook Notification qui depose un fichier temoin.
        string flag = Path.Combine(waitingRoot, slug + ".waiting");
        File.WriteAllText(flag, string.Empty);
        Assert(SettleState(monitor, slug, ClaudeState.Waiting) == ClaudeState.Waiting,
            "[claude] un temoin du hook Notification declenche la pastille rouge");

        // L'utilisateur tranche, le transcript avance, le temoin est consomme.
        Append(monitor, file, UserToolResult());
        Assert(StateOf(monitor, slug) != ClaudeState.Waiting,
            "[claude] le temoin est consomme des que le transcript avance");
        Assert(!File.Exists(flag), "[claude] le fichier temoin est supprime du disque");

        try { Directory.Delete(root, true); } catch { }
    }

    /// <summary>Attend qu'un etat attendu apparaisse, pour les signaux venus du disque.</summary>
    private static ClaudeState SettleState(ClaudeActivityMonitor monitor, string slug,
        ClaudeState expected, int milliseconds = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        ClaudeState state;

        do
        {
            state = StateOf(monitor, slug);
            if (state == expected) return state;
            Pump(100);
        }
        while (DateTime.UtcNow < deadline);

        return state;
    }

    private static ClaudeState StateOf(ClaudeActivityMonitor monitor, string slug) =>
        monitor.Snapshot().TryGetValue(slug, out var state) ? state : ClaudeState.None;

    /// <summary>
    /// Ecrit une entree puis attend que le moniteur l'ait vraiment prise en compte.
    /// Sans cette attente, une assertion du type "l'etat reste Busy" passerait parce que
    /// la lecture n'a pas encore eu lieu, pas parce que la regle est bonne.
    /// </summary>
    private static void Append(ClaudeActivityMonitor monitor, string file, string line)
    {
        File.AppendAllText(file, line + "\n");

        // Latence du FileSystemWatcher, puis anti-rebond de lecture du moniteur.
        var deadline = DateTime.UtcNow.AddMilliseconds(1000);
        while (DateTime.UtcNow < deadline)
        {
            Pump(120);
            monitor.Snapshot();
        }
    }

    private static string Metadata(string type) => $"{{\"type\":\"{type}\"}}";

    /// <summary>Une entree assistant telle que Claude Code les ecrit: un bloc, un stop_reason.</summary>
    private static string Assistant(string blockType, string stopReason) =>
        "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"stop_reason\":" +
        $"\"{stopReason}\",\"content\":[{{\"type\":\"{blockType}\"}}]}}}}";

    private static string AssistantFinalAnswer() => Assistant("text", "end_turn");

    /// <summary>Texte ecrit au milieu d'un tour, juste avant un appel d'outil.</summary>
    private static string AssistantInterimText() => Assistant("text", "tool_use");

    private static string AssistantToolUse() => Assistant("tool_use", "tool_use");

    /// <summary>Appel d'outil nomme: c'est le nom qui dit si Claude rend la main.</summary>
    private static string AssistantToolCall(string name) =>
        "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"stop_reason\":\"tool_use\"," +
        $"\"content\":[{{\"type\":\"tool_use\",\"name\":\"{name}\"}}]}}}}";

    private static string AssistantThinking() => Assistant("thinking", "tool_use");

    private static string AssistantStreaming() =>
        "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"stop_reason\":null," +
        "\"content\":[{\"type\":\"text\"}]}}";

    private static string UserToolResult() =>
        "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":" +
        "[{\"type\":\"tool_result\"}]}}";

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
