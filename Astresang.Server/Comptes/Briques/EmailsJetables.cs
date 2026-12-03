namespace Astresang.Server.Comptes.Briques;

/// <summary>Filtrage local avec autorisations prioritaires ; aucune requête réseau [A9].</summary>
public sealed class EmailsJetables
{
    private readonly HashSet<string> domaines;
    private readonly HashSet<string> autorises;
    public int Nombre => domaines.Count;
    public string Etat { get; }
    private EmailsJetables(IEnumerable<string> domaines, IEnumerable<string> autorises, string etat)
    {
        this.domaines = Nettoyer(domaines);
        this.autorises = Nettoyer(autorises);
        Etat = etat;
    }
    private static HashSet<string> Nettoyer(IEnumerable<string> lignes) => new(lignes.Select(l => l.Trim().ToLowerInvariant())
        .Where(l => l.Length > 0 && !l.StartsWith('#')), StringComparer.Ordinal);

    public static EmailsJetables Depuis(IEnumerable<string> domaines, IEnumerable<string>? autorises = null) =>
        new(domaines, autorises ?? [], "Liste chargée en mémoire.");

    public static EmailsJetables Charger(string fichierListe, string? fichierAutorises = null)
    {
        var messages = new List<string>();
        string[] Lire(string fichier)
        {
            try { return File.ReadAllLines(fichier); }
            catch (Exception erreur) when (erreur is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { messages.Add("Liste absente ou illisible : " + Path.GetFileName(fichier)); return []; }
        }
        string[] liste = Lire(fichierListe);
        string[] permissions = fichierAutorises is null ? [] : Lire(fichierAutorises);
        return new(liste, permissions, messages.Count == 0 ? "Listes chargées." : string.Join(" ; ", messages));
    }

    public bool EstJetable(string domaine)
    {
        if (string.IsNullOrWhiteSpace(domaine)) return false;
        string propre = domaine.Trim().TrimEnd('.').ToLowerInvariant();
        // Les sous-domaines autorisés sont prioritaires, même si un parent est jetable.
        for (int debut = 0; ;)
        {
            if (autorises.GetAlternateLookup<ReadOnlySpan<char>>().Contains(propre.AsSpan(debut))) return false;
            int point = propre.IndexOf('.', debut);
            if (point < 0) break;
            debut = point + 1;
        }
        for (int debut = 0; ;)
        {
            if (domaines.GetAlternateLookup<ReadOnlySpan<char>>().Contains(propre.AsSpan(debut))) return true;
            int point = propre.IndexOf('.', debut);
            if (point < 0) return false;
            debut = point + 1;
        }
    }
}
