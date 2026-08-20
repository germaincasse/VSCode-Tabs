using System.Text;
using System.Text.Json;

namespace VSCodeTabs.Core;

public enum ClaudeState
{
    /// <summary>Rien a signaler.</summary>
    None,

    /// <summary>Claude reflechit ou execute un outil dans ce projet.</summary>
    Busy,

    /// <summary>Claude a fini son tour et n'a pas encore ete vu.</summary>
    Done,

    /// <summary>Claude attend une reponse de l'utilisateur pour continuer.</summary>
    Waiting,
}

/// <summary>
/// Deduit l'activite de Claude Code par projet en surveillant les transcripts de session.
///
/// Aucune configuration requise: Claude Code append une ligne JSON a
/// ~/.claude/projects/&lt;slug&gt;/&lt;session&gt;.jsonl a chaque etape.
///
/// L'etat est decide par le CONTENU de la fin du transcript, jamais par la fraicheur des
/// ecritures. Une longue reflexion ou un outil qui tourne une minute n'ecrit rien pendant
/// ce temps: se fier au delai ferait passer l'onglet en "termine" alors que Claude travaille
/// toujours. La fraicheur ne sert qu'a savoir quand relire le fichier.
///
/// Un projet ne peut basculer en Done que s'il a d'abord ete vu en Busy. Sans cette regle,
/// ouvrir un projet dont la derniere session s'etait terminee normalement declencherait une
/// notification immediate.
///
/// L'etat Waiting a deux sources. Le transcript suffit pour les outils qui rendent la main
/// a l'utilisateur (AskUserQuestion, ExitPlanMode). Les demandes de permission, elles,
/// n'ecrivent rien tant qu'elles ne sont pas tranchees: elles passent par un fichier temoin
/// depose par le hook Notification de Claude Code, si l'utilisateur l'a installe.
/// </summary>
public sealed class ClaudeActivityMonitor : IDisposable
{
    private sealed class ProjectActivity
    {
        public string LastFile = string.Empty;
        public DateTime LastWriteUtc;
        public DateTime LastReadUtc;

        /// <summary>Une ecriture a ete observee depuis la derniere lecture de la queue.</summary>
        public bool Dirty;

        /// <summary>Derniere lecture de la queue: le tour est-il en cours ?</summary>
        public bool Working;

        /// <summary>Derniere lecture de la queue: Claude attend-il une reponse ?</summary>
        public bool AwaitingUser;

        /// <summary>Ce projet a-t-il ete vu en train de travailler ? Conditionne la notification.</summary>
        public bool WasBusy;
    }

    /// <summary>Verdict d'une lecture de fin de transcript.</summary>
    private readonly record struct TailVerdict(bool Working, bool AwaitingUser)
    {
        /// <summary>En cas de doute: en cours, et pas de question en attente.</summary>
        public static readonly TailVerdict Unknown = new(true, false);
    }

    private const int TailBytes = 256 * 1024;
    private const int TailLines = 60;
    private const string WaitingFlagExtension = ".waiting";
    private static readonly TimeSpan ReadThrottle = TimeSpan.FromMilliseconds(300);

    private readonly string _root;
    private readonly string _waitingRoot;
    private readonly FileSystemWatcher? _watcher;
    private readonly FileSystemWatcher? _waitingWatcher;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ProjectActivity> _projects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _waitingFlags = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _waitingTools;

    /// <summary>
    /// Au-dela de ce silence, un tour reste bloque en cours est considere comme abandonne.
    /// Filet de securite pour ne pas laisser une pastille bleue tourner indefiniment.
    /// </summary>
    public TimeSpan StaleWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Duree de vie d'un fichier temoin oublie par un Claude Code disparu.</summary>
    public TimeSpan WaitingFlagLifetime { get; set; } = TimeSpan.FromHours(4);

    /// <summary>Faux si le dossier de sessions Claude Code n'existe pas sur cette machine.</summary>
    public bool Available => _watcher is not null;

    /// <summary>Dossier ou le hook Notification depose ses fichiers temoins.</summary>
    public static string DefaultWaitingRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VSCodeTabs", "waiting");

    public ClaudeActivityMonitor(
        IEnumerable<string>? waitingTools = null,
        string? rootOverride = null,
        string? waitingRootOverride = null)
    {
        _waitingTools = new HashSet<string>(
            waitingTools ?? new[] { "AskUserQuestion", "ExitPlanMode" },
            StringComparer.OrdinalIgnoreCase);

        _root = rootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

        _waitingRoot = waitingRootOverride ?? DefaultWaitingRoot;

        _waitingWatcher = TryWatchWaitingFlags();

        if (!Directory.Exists(_root)) return;

        try
        {
            _watcher = new FileSystemWatcher(_root, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                InternalBufferSize = 64 * 1024,
            };

            _watcher.Changed += OnFileTouched;
            _watcher.Created += OnFileTouched;
            _watcher.Renamed += (_, e) => Record(e.FullPath);
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    // ---------------- Transcripts ----------------

    private void OnFileTouched(object sender, FileSystemEventArgs e) => Record(e.FullPath);

    private void Record(string fullPath)
    {
        string? slug = SlugFromPath(fullPath);
        if (slug is null) return;

        lock (_gate)
        {
            if (!_projects.TryGetValue(slug, out var project))
            {
                project = new ProjectActivity();
                _projects[slug] = project;
            }

            project.LastWriteUtc = DateTime.UtcNow;
            project.LastFile = fullPath;
            project.Dirty = true;
        }
    }

    private string? SlugFromPath(string fullPath)
    {
        try
        {
            string relative = Path.GetRelativePath(_root, fullPath);
            if (relative.StartsWith("..", StringComparison.Ordinal)) return null;

            int separator = relative.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            return separator > 0 ? relative[..separator] : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------------- Fichiers temoins du hook Notification ----------------

    private FileSystemWatcher? TryWatchWaitingFlags()
    {
        try
        {
            Directory.CreateDirectory(_waitingRoot);

            foreach (string file in Directory.EnumerateFiles(_waitingRoot, "*" + WaitingFlagExtension))
                RecordWaitingFlag(file);

            var watcher = new FileSystemWatcher(_waitingRoot, "*" + WaitingFlagExtension)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
            };

            watcher.Created += (_, e) => RecordWaitingFlag(e.FullPath);
            watcher.Changed += (_, e) => RecordWaitingFlag(e.FullPath);
            watcher.Deleted += (_, e) => ForgetWaitingFlag(e.FullPath);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            return null;
        }
    }

    private void RecordWaitingFlag(string path)
    {
        try
        {
            string slug = Path.GetFileNameWithoutExtension(path);
            if (slug.Length == 0) return;

            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UtcNow;
            lock (_gate) _waitingFlags[slug] = stamp;
        }
        catch
        {
            // Fichier deja disparu.
        }
    }

    private void ForgetWaitingFlag(string path)
    {
        string slug = Path.GetFileNameWithoutExtension(path);
        if (slug.Length == 0) return;
        lock (_gate) _waitingFlags.Remove(slug);
    }

    private void DropWaitingFlag(string slug)
    {
        lock (_gate) _waitingFlags.Remove(slug);

        try
        {
            string path = Path.Combine(_waitingRoot, slug + WaitingFlagExtension);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Le fichier sera reconsomme au prochain passage.
        }
    }

    // ---------------- Etat ----------------

    /// <summary>
    /// Etat courant de chaque projet observe depuis le demarrage.
    /// A appeler regulierement depuis le thread UI.
    /// </summary>
    public Dictionary<string, ClaudeState> Snapshot()
    {
        var now = DateTime.UtcNow;
        var result = new Dictionary<string, ClaudeState>(StringComparer.OrdinalIgnoreCase);

        List<string> slugs;
        lock (_gate) slugs = _projects.Keys.Union(_waitingFlags.Keys, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (string slug in slugs)
        {
            ProjectActivity? project;
            string file;
            bool needsRead;

            lock (_gate)
            {
                _projects.TryGetValue(slug, out project);
                file = project?.LastFile ?? string.Empty;
                needsRead = project is { Dirty: true } && file.Length > 0
                            && now - project.LastReadUtc > ReadThrottle;
            }

            if (needsRead && project is not null)
            {
                var verdict = ReadTail(file, _waitingTools);
                lock (_gate)
                {
                    project.Working = verdict.Working;
                    project.AwaitingUser = verdict.AwaitingUser;
                    project.Dirty = false;
                    project.LastReadUtc = now;
                    if (verdict.Working && !verdict.AwaitingUser) project.WasBusy = true;
                }
            }

            result[slug] = Evaluate(slug, project, now);
        }

        return result;
    }

    private ClaudeState Evaluate(string slug, ProjectActivity? project, DateTime now)
    {
        bool hookWaiting;
        DateTime flagStamp;

        lock (_gate) hookWaiting = _waitingFlags.TryGetValue(slug, out flagStamp);

        if (hookWaiting)
        {
            // Temoin oublie par un Claude Code disparu.
            if (now - flagStamp > WaitingFlagLifetime)
            {
                DropWaitingFlag(slug);
                hookWaiting = false;
            }
            // Le transcript a avance depuis la question: elle a donc ete tranchee.
            else if (project is not null && project.LastWriteUtc > flagStamp)
            {
                DropWaitingFlag(slug);
                hookWaiting = false;
            }
        }

        if (project is null) return hookWaiting ? ClaudeState.Waiting : ClaudeState.None;

        lock (_gate)
        {
            if (hookWaiting || project.AwaitingUser) return ClaudeState.Waiting;

            bool stale = now - project.LastWriteUtc > StaleWindow;
            if (project.Working && !stale) return ClaudeState.Busy;

            return project.WasBusy ? ClaudeState.Done : ClaudeState.None;
        }
    }

    /// <summary>
    /// Marque le projet comme vu: il repasse a None jusqu'a la prochaine activite reelle.
    /// Ne touche pas a l'etat Waiting, qui se resout tout seul quand la question est tranchee.
    /// </summary>
    public void Acknowledge(string slug)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(slug, out var project)) return;
            project.WasBusy = false;
        }
    }

    /// <summary>
    /// Lit la fin du transcript. On remonte les lignes a l'envers et on s'arrete a la
    /// premiere entree significative:
    ///
    ///   - "user"      : une demande ou un resultat d'outil, donc le tour continue
    ///   - "assistant" : c'est stop_reason qui dit si le tour est fini, et le nom de
    ///                   l'outil appele qui dit si Claude attend une reponse
    ///
    /// Le contenu des blocs ne suffit pas a conclure qu'un tour est fini. Claude ecrit du
    /// texte AVANT d'appeler un outil, et chaque bloc part dans sa propre ligne: une entree
    /// "text" au milieu d'un tour est parfaitement normale. Elle porte alors
    /// stop_reason=tool_use, la seule difference avec la reponse finale qui porte end_turn.
    ///
    /// Tout le reste (attachment, ai-title, mode, queue-operation...) est ignore.
    /// </summary>
    private static TailVerdict ReadTail(string path, HashSet<string> waitingTools)
    {
        try
        {
            foreach (string line in ReadLastLines(path))
            {
                JsonElement root;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    root = document.RootElement.Clone();
                }
                catch
                {
                    continue; // ligne tronquee ou entree exotique
                }

                if (!root.TryGetProperty("type", out var typeProperty)) continue;
                string type = typeProperty.GetString() ?? string.Empty;

                if (type == "user") return new TailVerdict(Working: true, AwaitingUser: false);
                if (type != "assistant") continue;

                if (!root.TryGetProperty("message", out var message)) return TailVerdict.Unknown;

                bool awaiting = CallsWaitingTool(message, waitingTools);

                bool working = true;
                if (message.TryGetProperty("stop_reason", out var stopReason) &&
                    stopReason.ValueKind == JsonValueKind.String)
                {
                    working = !TurnEndingReasons.Contains(stopReason.GetString() ?? string.Empty);
                }

                return new TailVerdict(working, awaiting);
            }
        }
        catch
        {
            // Fichier verrouille, supprime ou illisible.
        }

        return TailVerdict.Unknown;
    }

    /// <summary>Vrai si la derniere entree appelle un outil qui rend la main a l'utilisateur.</summary>
    private static bool CallsWaitingTool(JsonElement message, HashSet<string> waitingTools)
    {
        if (waitingTools.Count == 0) return false;
        if (!message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var block in content.EnumerateArray())
        {
            if (!block.TryGetProperty("type", out var blockType)) continue;
            if (blockType.GetString() != "tool_use") continue;

            if (block.TryGetProperty("name", out var name) &&
                name.GetString() is { } toolName &&
                waitingTools.Contains(toolName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Valeurs de stop_reason qui signifient que le modele a rendu la main pour de bon.
    /// Tout le reste (tool_use, pause_turn, absent) veut dire que le tour continue.
    /// </summary>
    private static readonly HashSet<string> TurnEndingReasons = new(StringComparer.Ordinal)
    {
        "end_turn",
        "stop_sequence",
        "max_tokens",
        "refusal",
    };

    /// <summary>Retourne les dernieres lignes completes du fichier, de la plus recente a la plus ancienne.</summary>
    private static IEnumerable<string> ReadLastLines(string path)
    {
        var lines = new List<string>();

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        long length = stream.Length;
        if (length == 0) return lines;

        int toRead = (int)Math.Min(TailBytes, length);
        stream.Seek(length - toRead, SeekOrigin.Begin);

        var buffer = new byte[toRead];
        int read = stream.Read(buffer, 0, toRead);
        string text = Encoding.UTF8.GetString(buffer, 0, read);

        var split = text.Split('\n');

        // Si on n'a pas lu depuis le debut, la premiere ligne est probablement coupee.
        int floor = toRead < length ? 1 : 0;

        for (int i = split.Length - 1; i >= floor && lines.Count < TailLines; i--)
        {
            string line = split[i].Trim('\r', ' ', '\t');
            if (line.Length > 1 && line[0] == '{') lines.Add(line);
        }

        return lines;
    }

    public void Dispose()
    {
        foreach (var watcher in new[] { _watcher, _waitingWatcher })
        {
            if (watcher is null) continue;
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
    }
}
