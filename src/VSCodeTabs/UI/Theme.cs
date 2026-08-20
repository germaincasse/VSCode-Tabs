using System.Drawing.Text;

namespace VSCodeTabs.UI;

/// <summary>Palette calquee sur le theme Dark Modern de VSCode.</summary>
public static class Theme
{
    public static readonly Color TitleBar = ColorTranslator.FromHtml("#181818");
    public static readonly Color Content = ColorTranslator.FromHtml("#1F1F1F");
    public static readonly Color TabActive = ColorTranslator.FromHtml("#1F1F1F");
    public static readonly Color TabHover = ColorTranslator.FromHtml("#242424");
    public static readonly Color Border = ColorTranslator.FromHtml("#2B2B2B");
    public static readonly Color Accent = ColorTranslator.FromHtml("#0078D4");
    public static readonly Color TextActive = ColorTranslator.FromHtml("#FFFFFF");
    public static readonly Color TextInactive = ColorTranslator.FromHtml("#9D9D9D");
    public static readonly Color ButtonHover = ColorTranslator.FromHtml("#2E2E2E");
    public static readonly Color CloseHover = ColorTranslator.FromHtml("#C42B1C");

    /// <summary>Pastille bleue: Claude travaille dans cet onglet.</summary>
    public static readonly Color ClaudeBusy = ColorTranslator.FromHtml("#3B9EFF");

    /// <summary>Pastille orange: Claude a fini et l'onglet n'a pas encore ete consulte.</summary>
    public static readonly Color ClaudeDone = ColorTranslator.FromHtml("#D97757");

    /// <summary>Pastille rouge: Claude attend une reponse pour continuer.</summary>
    public static readonly Color ClaudeWaiting = ColorTranslator.FromHtml("#E5484D");

    /// <summary>Palette proposee au clic droit pour colorer un onglet.</summary>
    public static readonly (string Name, Color Value)[] TabPalette =
    {
        ("Rouge", ColorTranslator.FromHtml("#E5534B")),
        ("Orange", ColorTranslator.FromHtml("#D97757")),
        ("Jaune", ColorTranslator.FromHtml("#D4A72C")),
        ("Vert", ColorTranslator.FromHtml("#3FB950")),
        ("Cyan", ColorTranslator.FromHtml("#2CBFC7")),
        ("Bleu", ColorTranslator.FromHtml("#4C8DFF")),
        ("Violet", ColorTranslator.FromHtml("#A371F7")),
        ("Rose", ColorTranslator.FromHtml("#E85AAD")),
    };

    /// <summary>Melange une couleur vers le fond, pour les onglets inactifs.</summary>
    public static Color Dim(Color color, double amount)
    {
        int Blend(int channel, int background) =>
            (int)Math.Round(channel * (1 - amount) + background * amount);

        return Color.FromArgb(
            Blend(color.R, TitleBar.R),
            Blend(color.G, TitleBar.G),
            Blend(color.B, TitleBar.B));
    }

    /// <summary>Police d'icones systeme disponible (Fluent sur Windows 11, MDL2 sur Windows 10).</summary>
    public static string IconFontName { get; } = PickIconFont();

    public const string GlyphMinimize = "\uE921";
    public const string GlyphMaximize = "\uE922";
    public const string GlyphRestore = "\uE923";
    public const string GlyphClose = "\uE8BB";
    public const string GlyphAdd = "\uE710";

    private static string PickIconFont()
    {
        using var installed = new InstalledFontCollection();
        var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (names.Contains("Segoe Fluent Icons")) return "Segoe Fluent Icons";
        if (names.Contains("Segoe MDL2 Assets")) return "Segoe MDL2 Assets";
        return "Segoe UI Symbol";
    }
}
