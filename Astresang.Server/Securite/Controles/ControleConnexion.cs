using Astresang.Server.Network;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Le même personnage ouvert deux fois : les deux copies jouaient, et la dernière sauvegarde
/// écrasait l'autre (kamas, objets). Comme sur le jeu officiel, la nouvelle connexion l'emporte :
/// l'ancienne est fermée, et l'on attend qu'elle ait sauvé et quitté le registre avant de charger
/// le personnage depuis la base. Si elle ne part pas à temps, la nouvelle est refusée.
/// </summary>
public static class ControleConnexion
{
    public static readonly TimeSpan Attente = TimeSpan.FromSeconds(10);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, object> Portes = new();

    /// <summary>
    /// La porte d'un personnage : le contrôle et le chargement se font derrière elle, d'un seul geste
    /// (étape D1b-123). À demander après avoir vérifié que le personnage est au compte : une entrée
    /// par personnage qui existe, pas par id envoyé.
    /// </summary>
    internal static object PorteDe(long personnage) => Portes.GetOrAdd(personnage, _ => new object());

    public static bool LibererLaPlace(long personnage, Guid moi, Func<IEnumerable<(Guid Id, long Personnage)>> sessions,
                                      Action<Guid> fermer, TimeSpan attente)
    {
        var autres = sessions().Where(s => s.Personnage == personnage && s.Id != moi).Select(s => s.Id).ToList();
        if (autres.Count == 0) return true;

        foreach (var id in autres)
        {
            Console.WriteLine($"[Connexion] Le personnage {personnage} est déjà en jeu (session {id}) : " +
                              "l'ancienne connexion est fermée.");
            fermer(id);
        }

        var fin = DateTime.UtcNow + attente;
        while (DateTime.UtcNow < fin)
        {
            if (!sessions().Any(s => s.Personnage == personnage && s.Id != moi)) return true;
            Thread.Sleep(50);
        }
        return Triches.Refuser("Connexion",
            $"le personnage {personnage} est toujours en jeu sur une autre connexion");
    }

    /// <summary>Le contrôle branché dans <c>CharacterSelectionHandler.SelectCharacter</c>.</summary>
    public static bool LibererLaPlace(long personnage)
        => LibererLaPlace(personnage, SessionContext.Current.Id,
                          () => GameNodeProxy.SesionesVivas.Values.Select(s => (s.Id, s.CharacterId)),
                          Fermer, Attente);

    private static void Fermer(Guid id)
    {
        GameNodeProxy.SesionesVivas.TryGetValue(id, out var session);
        try { session?.Stream?.Socket?.Close(); } catch (Exception) { }
        try { session?.Stream?.Close(); } catch (Exception) { }
    }
}
