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

        /// <summary>Ce projet a-t-il ete vu en train de travailler ? Conditionne la notification.</summary>
        public bool WasBusy;
    }

    private const int TailBytes = 256 * 1024;
    private const int TailLines = 60;
    private static readonly TimeSpan ReadThrottle = TimeSpan.FromMilliseconds(300);

    private readonly string _root;
    private readonly FileSystemWatcher? _watcher;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ProjectActivity> _projects = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Au-dela de ce silence, un tour reste bloque en cours est considere comme abandonne.
    /// Filet de securite pour ne pas laisser une pastille bleue tourner indefiniment.
    /// </summary>
    public TimeSpan StaleWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Faux si le dossier de sessions Claude Code n'existe pas sur cette machine.</summary>
    public bool Available => _watcher is not null;

    public ClaudeActivityMonitor(string? rootOverride = null)
    {
        _root = rootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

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

    /// <summary>
    /// Etat courant de chaque projet observe depuis le demarrage.
    /// A appeler regulierement depuis le thread UI.
    /// </summary>
    public Dictionary<string, ClaudeState> Snapshot()
    {
        var now = DateTime.UtcNow;
        var result = new Dictionary<string, ClaudeState>(StringComparer.OrdinalIgnoreCase);

        List<KeyValuePair<string, ProjectActivity>> items;
        lock (_gate) items = _projects.ToList();

        foreach (var (slug, project) in items)
        {
            string file;
            bool needsRead;

            lock (_gate)
            {
                file = project.LastFile;
                needsRead = project.Dirty && file.Length > 0 && now - project.LastReadUtc > ReadThrottle;
            }

            if (needsRead)
            {
                bool working = TailSaysWorking(file);
                lock (_gate)
                {
                    project.Working = working;
                    project.Dirty = false;
                    project.LastReadUtc = now;
                    if (working) project.WasBusy = true;
                }
            }

            lock (_gate)
            {
                bool stale = now - project.LastWriteUtc > StaleWindow;

                result[slug] = project.Working && !stale
                    ? ClaudeState.Busy
                    : project.WasBusy ? ClaudeState.Done : ClaudeState.None;
            }
        }

        return result;
    }

    /// <summary>
    /// Marque le projet comme vu: il repasse a None jusqu'a la prochaine activite reelle.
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

    /// <summary>
    /// Lit la fin du transcript et decide si le tour est encore en cours. On remonte les
    /// lignes a l'envers et on s'arrete a la premiere entree significative:
    ///
    ///   - "user"      : une demande ou un resultat d'outil, donc le tour continue
    ///   - "assistant" : c'est stop_reason qui tranche
    ///
    /// Le contenu des blocs ne suffit pas. Claude ecrit du texte AVANT d'appeler un outil,
    /// et chaque bloc part dans sa propre ligne: une entree "text" au milieu d'un tour est
    /// parfaitement normale. Elle porte alors stop_reason=tool_use, la seule difference
    /// avec la reponse finale qui porte end_turn.
    ///
    /// Tout le reste (attachment, ai-title, mode, queue-operation...) est ignore.
    /// En cas de doute on repond "en cours": mieux vaut une pastille bleue de trop qu'une
    /// notification orange qui ment.
    /// </summary>
    private static bool TailSaysWorking(string path)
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

                if (type == "user") return true;
                if (type != "assistant") continue;

                if (!root.TryGetProperty("message", out var message) ||
                    !message.TryGetProperty("stop_reason", out var stopReason) ||
                    stopReason.ValueKind != JsonValueKind.String)
                {
                    return true; // reponse encore en cours de streaming
                }

                return !TurnEndingReasons.Contains(stopReason.GetString() ?? string.Empty);
            }
        }
        catch
        {
            // Fichier verrouille, supprime ou illisible.
        }

        return true;
    }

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
        if (_watcher is null) return;
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
    }
}
