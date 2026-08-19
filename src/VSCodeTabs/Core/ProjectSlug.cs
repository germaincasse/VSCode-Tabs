using System.Text;

namespace VSCodeTabs.Core;

/// <summary>
/// Claude Code range ses sessions dans ~/.claude/projects/&lt;slug&gt;/, ou le slug est le chemin
/// du projet avec tout caractere non alphanumerique remplace par un tiret.
///
/// Exemple: "c:\Users\germa\Documents\GitHub\mon projet"
///       -> "c--Users-germa-Documents-GitHub-mon-projet"
///
/// On ne peut pas decoder un slug (les tirets sont ambigus), mais on peut encoder le nom
/// de projet affiche dans un onglet et verifier que le slug se termine par ce nom.
/// </summary>
public static class ProjectSlug
{
    public static string Encode(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
            sb.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        return sb.ToString();
    }

    /// <summary>
    /// Vrai si le slug designe un projet dont le dossier final est <paramref name="encodedLabel"/>.
    /// La comparaison exige une frontiere sur un tiret pour eviter que "poker" ne matche
    /// un slug se terminant par "runout-poker".
    /// </summary>
    public static bool Matches(string slug, string encodedLabel)
    {
        if (string.IsNullOrEmpty(slug) || string.IsNullOrEmpty(encodedLabel)) return false;

        if (slug.Equals(encodedLabel, StringComparison.OrdinalIgnoreCase)) return true;

        return slug.Length > encodedLabel.Length
               && slug.EndsWith(encodedLabel, StringComparison.OrdinalIgnoreCase)
               && slug[slug.Length - encodedLabel.Length - 1] == '-';
    }
}
