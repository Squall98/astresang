using System.Globalization;
using System.Text;

namespace Astresang.Server.Comptes.Briques;

public sealed record ReglagesEmail
{
    public bool RetirerSuffixePlus { get; init; } = true;
    public string SeparateursSuffixe { get; init; } = "+";
    public IReadOnlyCollection<string> DomainesSansPoints { get; init; } = new[] { "gmail.com", "googlemail.com" };
    public IReadOnlyDictionary<string, string> AliasDomaines { get; init; } =
        new Dictionary<string, string> { ["googlemail.com"] = "gmail.com" };
}
public sealed record ResultatEmail(bool Valide, string? Raison = null, string? Affichage = null,
    string? Canonique = null, string? Domaine = null);

/// <summary>Construit une clé d'unicité ; seuls les fournisseurs déclarés fusionnent les points [RF.12, S1.2].</summary>
public sealed class NormalisationEmail
{
    private readonly bool retirerSuffixe;
    private readonly char[] separateurs;
    private readonly HashSet<string> sansPoints;
    private readonly Dictionary<string, string> alias;
    public NormalisationEmail(ReglagesEmail? reglages = null)
    {
        reglages ??= new();
        retirerSuffixe = reglages.RetirerSuffixePlus;
        separateurs = reglages.SeparateursSuffixe.ToCharArray();
        sansPoints = new(reglages.DomainesSansPoints.Select(DomaineAscii), StringComparer.Ordinal);
        alias = reglages.AliasDomaines.ToDictionary(p => DomaineAscii(p.Key), p => DomaineAscii(p.Value), StringComparer.Ordinal);
        // Refuser les cycles de configuration, sans dépendre d'un nombre arbitraire d'alias.
        foreach (string domaine in alias.Keys) ResoudreAlias(domaine);
    }

    private static string DomaineAscii(string domaine) => new IdnMapping { UseStd3AsciiRules = true }.GetAscii(domaine).ToLowerInvariant();
    private string ResoudreAlias(string domaine)
    {
        var visites = new HashSet<string>(StringComparer.Ordinal);
        while (alias.TryGetValue(domaine, out string? suivant))
        {
            if (!visites.Add(domaine)) throw new ArgumentException("Cycle dans les alias de domaine.");
            domaine = suivant;
        }
        return domaine;
    }

    public ResultatEmail Analyser(string saisie)
    {
        string texte = (saisie ?? "").Trim();
        if (texte.Length > 254) return new(false, "Domaine ou longueur invalide.");
        // Forme Unicode unique (relecture Claude) : « é » composé et « e » + accent séparé donnent la même adresse,
        // sinon deux comptes pourraient prendre la même adresse visible.
        if (!texte.IsNormalized(NormalizationForm.FormC)) texte = texte.Normalize(NormalizationForm.FormC);
        int arobase = texte.IndexOf('@');
        if (arobase <= 0 || arobase != texte.LastIndexOf('@')) return new(false, "L'adresse doit contenir un seul @.");
        string local = texte[..arobase];
        string domaineAffiche = texte[(arobase + 1)..].ToLowerInvariant();
        if (local.Length > 64 || !local.All(CaractereLocalPermis) || local[0] == '.' || local[^1] == '.' || local.Contains(".."))
            return new(false, "Partie locale invalide.");
        string domaine;
        try { domaine = DomaineAscii(domaineAffiche); }
        catch (ArgumentException) { return new(false, "Domaine invalide."); }
        if (!DomaineValide(domaine) || local.Length + domaine.Length + 1 > 254 || texte.Length > 254)
            return new(false, "Domaine ou longueur invalide.");
        string original = domaine;
        domaine = ResoudreAlias(domaine);
        if (!DomaineValide(domaine)) return new(false, "Alias de domaine invalide.");
        string cleLocale = local.ToLowerInvariant();
        if (retirerSuffixe)
        {
            int indice = cleLocale.IndexOfAny(separateurs);
            if (indice >= 0) cleLocale = cleLocale[..indice];
        }
        if (sansPoints.Contains(original) || sansPoints.Contains(domaine)) cleLocale = cleLocale.Replace(".", "");
        if (cleLocale.Length == 0 || cleLocale.Length + domaine.Length + 1 > 254) return new(false, "Partie locale canonique vide ou trop longue.");
        return new(true, Affichage: local + "@" + domaineAffiche, Canonique: cleLocale + "@" + domaine, Domaine: domaine);
    }

    /// <summary>Caractères « atext » de la RFC 5322 et le point, plus les lettres et chiffres non ASCII (adresses
    /// internationales). Refuse les séparateurs d'en-tête (<c>, ; &lt; &gt; ( ) :</c>) qui pourraient ajouter un
    /// destinataire dans un email envoyé par le site (relecture Claude).</summary>
    private static bool CaractereLocalPermis(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '!' or '#' or '$' or '%' or '&' or '\''
            or '*' or '+' or '-' or '/' or '=' or '?' or '^' or '_' or '`' or '{' or '|' or '}' or '~'
        || (c > 127 && (char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark));

    private static bool DomaineValide(string domaine)
    {
        if (domaine.Length > 253 || !domaine.Contains('.')) return false;
        string[] etiquettes = domaine.Split('.');
        if (etiquettes.Any(e => e.Length is < 1 or > 63 || e[0] == '-' || e[^1] == '-' ||
            e.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')))) return false;
        return !etiquettes[^1].All(char.IsAsciiDigit);
    }

    /// <summary>Signalement au staff uniquement : cette clé ne décide jamais de l'unicité [RF.12].</summary>
    public string CleRessemblance(string canonique)
    {
        ArgumentNullException.ThrowIfNull(canonique);
        int indice = canonique.LastIndexOf('@');
        if (indice <= 0) throw new ArgumentException("Adresse canonique attendue.", nameof(canonique));
        // La partie locale est déjà en minuscules ; un domaine non ASCII est en « xn-- » et ne se compare pas.
        return LettresRessemblantes.EnLatin(canonique[..indice]).Replace(".", "") + canonique[indice..];
    }
}
