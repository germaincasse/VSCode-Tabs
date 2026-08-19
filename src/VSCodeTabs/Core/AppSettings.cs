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
    /// "owned" (defaut) garde les fenetres top-level et les rend simplement solidaires de
    /// l'hote: obligatoire pour les applications Chromium, dont VSCode.
    /// "child" les reparente vraiment (SetParent): suivi plus fluide mais casse les menus
    /// de VSCode. A reserver aux applications Win32 classiques.
    /// </summary>
    public string DockMode { get; set; } = "owned";

    /// <summary>Pastilles d'activite Claude Code sur les onglets.</summary>
    public bool ClaudeIndicators { get; set; } = true;

    /// <summary>Delai sans ecriture au-dela duquel Claude est considere comme inactif.</summary>
    public int ClaudeBusyWindowMs { get; set; } = 5000;

    /// <summary>Couleur choisie par projet, en hexadecimal. Cle = nom affiche de l'onglet.</summary>
    public Dictionary<string, string> TabColors { get; set; } = new();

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
