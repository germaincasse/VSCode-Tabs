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
/// ~/.claude/projects/&lt;slug&gt;/&lt;session&gt;.jsonl a chaque etape (reflexion, appel d'outil,
/// resultat d'outil, reponse). On regarde donc deux choses:
///   - la fraicheur des ecritures, qui dit si quelque chose se passe maintenant,
///   - la queue du fichier, qui dit si le tour est termine (dernier message assistant
///     purement textuel) ou en cours (thinking, tool_use, tool_result).
/// </summary>
public sealed class ClaudeActivityMonitor : IDisposable
{
    private sealed class ProjectActivity
    {
        public DateTime LastWriteUtc;
        public string LastFile = string.Empty;
        public bool SawActivity;
        public bool Working = true;
        public DateTime LastTailReadUtc;
    }

    private const int TailBytes = 256 * 1024;
    private const int TailLines = 60;

    private readonly string _root;
    private readonly FileSystemWatcher? _watcher;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ProjectActivity> _projects = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Delai sans ecriture au-dela duquel on considere que plus rien ne tourne.</summary>
    public TimeSpan BusyWindow { get; set; } = TimeSpan.FromSeconds(5);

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
            project.SawActivity = true;
            project.Working = true; // la lecture de queue affinera au prochain snapshot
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
    /// Etat courant de chaque projet ayant montre de l'activite depuis le demarrage.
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
            bool sawActivity;
            bool working;
            DateTime lastWrite;
            string file;

            lock (_gate)
            {
                sawActivity = project.SawActivity;
                working = project.Working;
                lastWrite = project.LastWriteUtc;
                file = project.LastFile;
            }

            if (!sawActivity)
            {
                result[slug] = ClaudeState.None;
                continue;
            }

            bool recent = now - lastWrite < BusyWindow;

            // On ne relit la queue que tant qu'il se passe quelque chose, et au plus deux fois
            // par seconde: les transcripts peuvent peser des centaines de megaoctets.
            bool shouldRead = (recent || working)
                              && now - project.LastTailReadUtc > TimeSpan.FromMilliseconds(500)
                              && file.Length > 0;

            if (shouldRead)
            {
                bool tailWorking = TailSaysWorking(file);
                lock (_gate)
                {
                    project.Working = tailWorking;
                    project.LastTailReadUtc = now;
                }
                working = tailWorking;
            }

            result[slug] = working && recent ? ClaudeState.Busy : ClaudeState.Done;
        }

        return result;
    }

    /// <summary>
    /// Marque le projet comme vu: il repasse a None jusqu'a la prochaine activite.
    /// </summary>
    public void Acknowledge(string slug)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(slug, out var project)) return;
            project.SawActivity = false;
            project.Working = false;
        }
    }

    /// <summary>
    /// Lit la fin du transcript et decide si le tour est encore en cours.
    /// En cas de doute on repond "en cours": mieux vaut une pastille bleue de trop
    /// qu'une notification orange qui ment.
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

                // Un resultat d'outil signifie que le tour se poursuit.
                if (type == "user") return true;

                // Tout le reste (file-history-snapshot, ai-title, mode, attachment...) n'informe pas.
                if (type != "assistant") continue;

                if (!root.TryGetProperty("message", out var message) ||
                    !message.TryGetProperty("content", out var content) ||
                    content.ValueKind != JsonValueKind.Array)
                {
                    return true;
                }

                bool hasText = false;
                foreach (var block in content.EnumerateArray())
                {
                    string blockType = block.TryGetProperty("type", out var b) ? b.GetString() ?? string.Empty : string.Empty;
                    if (blockType == "tool_use") return true;   // un outil part, ca continue
                    if (blockType == "text") hasText = true;
                }

                // Un bloc "thinking" seul veut dire que la reponse n'est pas encore ecrite.
                return !hasText;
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
