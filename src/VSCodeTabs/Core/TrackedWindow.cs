using VSCodeTabs.Native;

namespace VSCodeTabs.Core;

/// <summary>
/// Une fenetre d'editeur capturee, avec tout ce qu'il faut pour la rendre a son etat
/// d'origine si on la detache ou si l'application se ferme.
/// </summary>
public sealed class TrackedWindow
{
    public IntPtr Handle { get; init; }
    public uint ProcessId { get; init; }
    public string ProcessName { get; init; } = string.Empty;

    // Etat d'origine, capture au moment de l'attachement.
    public IntPtr OriginalParent { get; set; }
    public long OriginalOwner { get; set; }
    public long OriginalStyle { get; set; }
    public long OriginalExStyle { get; set; }
    public Win32.WINDOWPLACEMENT OriginalPlacement { get; set; }

    /// <summary>Fenetre hote a laquelle celle-ci est amarree.</summary>
    public IntPtr Container { get; set; }

    public DockMode Mode { get; set; } = DockMode.Owned;

    public bool IsDocked { get; set; }
    public string Title { get; set; } = string.Empty;

    private string _label = string.Empty;

    public string Label
    {
        get => _label;
        set
        {
            if (_label == value) return;
            _label = value;
            EncodedLabel = ProjectSlug.Encode(value);
        }
    }

    /// <summary>Nom du projet encode a la maniere des dossiers de session Claude Code.</summary>
    public string EncodedLabel { get; private set; } = string.Empty;

    /// <summary>Slug de session Claude Code associe, une fois la correspondance etablie.</summary>
    public string? ClaudeSlug { get; set; }

    public ClaudeState ClaudeState { get; set; } = ClaudeState.None;

    /// <summary>Couleur choisie par l'utilisateur pour cet onglet, si elle existe.</summary>
    public Color? Accent { get; set; }

    public bool IsAlive => Win32.IsWindow(Handle);

    /// <summary>
    /// Transforme "index.ts - mon-projet - Visual Studio Code" en "mon-projet".
    /// </summary>
    public static string BuildLabel(string title, IReadOnlyList<string> suffixes)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Sans titre";

        var parts = title
            .Split(" - ", StringSplitOptions.None)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        if (parts.Count == 0) return title.Trim();

        // On retire les suffixes applicatifs en fin de titre ("Visual Studio Code", etc).
        while (parts.Count > 1 &&
               suffixes.Any(s => string.Equals(parts[^1], s, StringComparison.OrdinalIgnoreCase)))
        {
            parts.RemoveAt(parts.Count - 1);
        }

        // Ce qui reste en dernier est le nom du workspace (rootName dans le titre VSCode).
        string label = parts[^1];

        // Marqueur de fichier non sauvegarde.
        label = label.TrimStart('●', '•', '*', ' ').Trim();

        return label.Length > 0 ? label : title.Trim();
    }
}
