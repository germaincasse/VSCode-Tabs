using System.Text.Json;
using System.Text.Json.Serialization;

namespace VSCodeTabs.Core;

/// <summary>
/// Configuration chargee depuis settings.json a cote de l'executable.
/// Le fichier est optionnel: les valeurs par defaut couvrent VSCode standard.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Noms de processus (sans .exe) consideres comme des editeurs a capturer.</summary>
    public List<string> ProcessNames { get; set; } = new()
    {
        "Code",
        "Code - Insiders",
        "VSCodium",
        "Cursor",
        "Windsurf",
        "Trae",
    };

    /// <summary>
    /// Prefixes de classe de fenetre acceptes. Tout ce qui est Electron/Chromium utilise
    /// Chrome_WidgetWin. Modifiable pour cibler un autre type d'application.
    /// </summary>
    public List<string> WindowClassPrefixes { get; set; } = new()
    {
        "Chrome_WidgetWin",
    };

    /// <summary>Suffixes d'application a retirer du titre pour obtenir le nom du projet.</summary>
    public List<string> TitleSuffixes { get; set; } = new()
    {
        "Visual Studio Code",
        "Visual Studio Code - Insiders",
        "Code - Insiders",
        "VSCodium",
        "Cursor",
        "Windsurf",
        "Trae",
        "Administrator",
    };

    /// <summary>Capture automatiquement toute nouvelle fenetre detectee.</summary>
    public bool AutoCapture { get; set; } = true;

    /// <summary>
    /// "child" (defaut) reparente vraiment les fenetres (SetParent): suivi au pixel,
    /// clipping automatique, rendu propre.
    /// "owned" les laisse top-level et se contente d'en faire des fenetres possedees par
    /// l'hote: aucun style touche, mais coins arrondis, ombre, et repositionnement differe.
    /// </summary>
    public string DockMode { get; set; } = "child";

    /// <summary>Pastilles d'activite Claude Code sur les onglets.</summary>
    public bool ClaudeIndicators { get; set; } = true;

    /// <summary>
    /// Outils dont l'appel signifie que Claude rend la main et attend une reponse.
    /// Leur presence en fin de transcript declenche la pastille rouge.
    /// </summary>
    public List<string> ClaudeWaitingTools { get; set; } = new()
    {
        "AskUserQuestion",
        "ExitPlanMode",
    };

    /// <summary>
    /// Silence au-dela duquel un tour reste bloque "en cours" est considere comme abandonne.
    /// L'etat normal est deduit du contenu du transcript, pas d'un delai.
    /// </summary>
    public int ClaudeStaleAfterMs { get; set; } = 600_000;

    /// <summary>Couleur choisie par projet, en hexadecimal. Cle = nom affiche de l'onglet.</summary>
    public Dictionary<string, string> TabColors { get; set; } = new();

    /// <summary>
    /// Ordre des onglets, par nom de projet, memorise d'une session a l'autre.
    /// Les projets fermes gardent une place en fin de liste pour retrouver un rang
    /// s'ils sont rouverts plus tard.
    /// </summary>
    public List<string> TabOrder { get; set; } = new();

    /// <summary>Nombre maximum de noms de projet retenus dans TabOrder.</summary>
    public int TabOrderMemory { get; set; } = 40;

    /// <summary>Hauteur de la barre d'onglets en pixels logiques.</summary>
    public int TabStripHeight { get; set; } = 36;

    /// <summary>Largeur maximale d'un onglet.</summary>
    public int MaxTabWidth { get; set; } = 240;

    /// <summary>Marge appliquee autour de la fenetre embarquee.</summary>
    public int ContentPadding { get; set; } = 0;

    /// <summary>Intervalle du filet de securite qui resynchronise l'etat, en millisecondes.</summary>
    public int PollIntervalMs { get; set; } = 1500;

    /// <summary>Commande utilisee pour ouvrir un nouveau projet.</summary>
    public string NewWindowCommand { get; set; } = "code";

    /// <summary>Raccourcis globaux Ctrl+Alt+PagePrec / PageSuiv pour changer d'onglet.</summary>
    public bool GlobalHotkeys { get; set; } = true;

    // Derniere geometrie de la fenetre hote, restauree au demarrage.
    public int WindowX { get; set; } = -1;
    public int WindowY { get; set; } = -1;
    public int WindowWidth { get; set; } = -1;
    public int WindowHeight { get; set; } = -1;
    public bool WindowMaximized { get; set; } = true;

    private static string ConfigPath =>
        Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings);
                if (loaded is not null) return loaded;
            }
        }
        catch
        {
            // Config illisible: on repart sur les defauts plutot que de bloquer le demarrage.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(this, SettingsJsonContext.Default.AppSettings);
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Ecriture best effort.
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
