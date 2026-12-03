using System.Globalization;

namespace Astresang.Server.Comptes.Briques;

public enum NiveauForce { TresFaible, Faible, Moyen, Bon, TresBon }
public sealed record ResultatForce(bool Acceptable, NiveauForce Niveau, int Score, IReadOnlyList<string> Conseils);

/// <summary>Conseil indicatif : seule la longueur de 6 à 256 éléments de texte est imposée [A1].</summary>
public sealed class ForceMotDePasse
{
    private readonly HashSet<string> courants;
    public ForceMotDePasse(IEnumerable<string>? courants = null) => this.courants = new(
        (courants ?? new[] { "password", "azerty", "qwerty", "123456" }).Select(m => m.Trim()).Where(m => m.Length > 0),
        StringComparer.OrdinalIgnoreCase);

    public static ForceMotDePasse ChargerCourants(string fichier) => new(File.Exists(fichier) ? File.ReadLines(fichier) : []);

    public ResultatForce Evaluer(string motDePasse, params string[] infosPersonnelles)
    {
        motDePasse ??= "";
        // Garde-fou avant tout calcul (relecture Claude) : 256 éléments de texte tiennent largement dans 4 096 caractères.
        if (motDePasse.Length > 4096) return new(false, NiveauForce.TresFaible, 0, new[] { "Limite ton mot de passe à 256 caractères." });
        int longueur = new StringInfo(motDePasse).LengthInTextElements;
        bool acceptable = longueur is >= 6 and <= 256;
        var conseils = new List<string>();
        if (longueur < 6) conseils.Add("Utilise au moins 6 caractères.");
        if (longueur > 256) conseils.Add("Limite ton mot de passe à 256 caractères.");
        if (longueur > 256) return new(false, NiveauForce.TresFaible, 0, conseils.AsReadOnly());
        string minuscule = motDePasse.ToLowerInvariant();
        string racine = minuscule.TrimEnd(minuscule.Reverse().TakeWhile(c => !char.IsLetter(c)).ToArray());
        bool courant = courants.Contains(minuscule) || (racine.Length > 0 && courants.Contains(racine));
        int varietes = (motDePasse.Any(char.IsLower) ? 1 : 0) + (motDePasse.Any(char.IsUpper) ? 1 : 0) +
            (motDePasse.Any(char.IsDigit) ? 1 : 0) + (motDePasse.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);
        int score = Math.Min(100, longueur * 3 + varietes * 5);
        bool suite = new[] { "abcdefghijklmnopqrstuvwxyz", "0123456789", "azertyuiop", "qwertyuiop" }
            .Any(s => Enumerable.Range(0, s.Length - 3).Any(i => minuscule.Contains(s.Substring(i, 4), StringComparison.Ordinal)));
        if (suite) { score -= 25; conseils.Add("Évite les suites de lettres ou de chiffres."); }
        bool repetition = false;
        for (int taille = 1; taille <= minuscule.Length / 2; taille++)
        {
            if (minuscule.Length % taille == 0 && Enumerable.Range(taille, minuscule.Length - taille).All(i => minuscule[i] == minuscule[i % taille]))
            { repetition = true; break; }
        }
        if (repetition) { score -= 35; conseils.Add("Évite de répéter le même groupe de caractères."); }
        if ((infosPersonnelles ?? []).Any(info => !string.IsNullOrWhiteSpace(info) && info.Length >= 3 && minuscule.Contains(info, StringComparison.OrdinalIgnoreCase)))
        { score -= 25; conseils.Add("Évite ton pseudo et tes informations personnelles."); }
        bool phrase = longueur >= 20 && motDePasse.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length >= 2;
        if (phrase) score = Math.Max(score, 65);
        if (courant) { score = 0; conseils.Add("Choisis un mot de passe absent des listes courantes."); }
        if (longueur < 6) score = Math.Min(score, 19);
        score = Math.Clamp(score, 0, 100);
        NiveauForce niveau = score switch { < 20 => NiveauForce.TresFaible, < 40 => NiveauForce.Faible, < 65 => NiveauForce.Moyen, < 85 => NiveauForce.Bon, _ => NiveauForce.TresBon };
        if (score < 65) conseils.Add("Ajoute quelques mots, la longueur compte plus que les symboles.");
        return new(acceptable, niveau, score, conseils.AsReadOnly());
    }
}
