using Astresang.Server.Reglages;

namespace Astresang.Server.Managers;

/// <summary>Réglages de la récolte (étape D1a-34).</summary>
internal sealed class ReglagesRecolte : IDeclareReglages
{
    public const string Repousse = "recolte.repousse_minutes";

    /// <summary>
    /// Étape D1a-75 : les métiers dont une récolte ne donne pas d'expérience. Le métier 1 (« Base » :
    /// eau, certaines plantes de quête) n'est pas dans la liste des métiers que le jeu reçoit en
    /// entrant : un irq pour lui fait lever au client « KeyNotFoundException: key '1' ».
    /// </summary>
    public const string MetiersSansExperience = "recolte.metiers_sans_experience";

    /// <summary>Valeur de repli si le réglage est illisible.</summary>
    private const string MetiersSansExperienceParDefaut = "1";

    public static int RepousseMinutes => (int)ReglagesServeur.Entier(Repousse);

    /// <summary>Vrai si une récolte de ce métier ne donne (et n'envoie) aucune expérience.</summary>
    public static bool SansExperience(int metier)
    {
        string liste;
        try { liste = ReglagesServeur.Valeur(MetiersSansExperience) ?? MetiersSansExperienceParDefaut; }
        catch { liste = MetiersSansExperienceParDefaut; }
        return Contient(liste, metier);
    }

    /// <summary>Lit une liste « 1, 5 ; 7 » et dit si le métier y est.</summary>
    internal static bool Contient(string liste, int metier)
    {
        foreach (var morceau in liste.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(morceau, out int id) && id == metier) return true;
        return false;
    }

    public IEnumerable<Reglage> Declarer()
    {
        // Aucun chiffre officiel connu : on garde les 5 minutes que le serveur avait déjà.
        yield return Reglage.Nombre(Repousse, "Métiers",
            "Temps (minutes) avant qu'une ressource récoltée repousse.", 5, 1, 1440);
        yield return Reglage.Texte(MetiersSansExperience, "Métiers",
            "Métiers dont la récolte ne donne pas d'expérience (numéros séparés par des virgules ; " +
            "1 = métier de base, inconnu de la liste des métiers du jeu).", MetiersSansExperienceParDefaut);
    }
}
