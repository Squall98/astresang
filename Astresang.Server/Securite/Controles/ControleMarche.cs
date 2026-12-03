using Astresang.Server.Network;
using Astresang.World.Maps;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// La marche. Hors combat, le serveur prenait la dernière case du chemin pour argent comptant : on
/// se « téléportait » dans la carte, à travers les murs. Le chemin doit maintenant partir de la case
/// où le serveur sait le personnage, n'avoir que des cases marchables, et sa dernière case doit être
/// atteignable à pied (huit directions, comme le jeu hors combat). En combat, le moteur recalcule
/// déjà le chemin et compte les PM ; il manquait seulement la case de départ.
/// </summary>
public static class ControleMarche
{
    public static Verdict Chemin(int caseActuelle, IReadOnlyList<int> cases, Func<int, bool> marchable,
                                 Func<int, bool>? traversable = null)
    {
        if (cases.Count == 0) return Verdict.Non("chemin vide");
        // Étape D1b-132 : une case que le jeu traverse sans s'y arrêter (CasesTraversables) compte en chemin,
        // jamais comme arrivée.
        Func<int, bool> passe = traversable == null ? marchable : c => marchable(c) || traversable(c);

        if (caseActuelle > 0 && cases[0] != caseActuelle)
            return Verdict.Non($"le chemin part de la case {cases[0]}, le personnage est sur la case {caseActuelle}");

        for (int i = 0; i < cases.Count; i++)
        {
            int c = cases[i];
            bool derniere = i == cases.Count - 1;
            if (!MapGeometry.IsValid(c) || !(derniere ? marchable(c) : passe(c)))
                return Verdict.Non($"la case {c} du chemin n'est pas marchable");
        }

        int depart = caseActuelle > 0 ? caseActuelle : cases[0];
        int arrivee = cases[^1];
        if (!Atteignable(depart, arrivee, passe))
            return Verdict.Non($"la case {arrivee} n'est pas atteignable à pied depuis la case {depart}");

        return Verdict.Oui;
    }

    public static Verdict DepartEnCombat(int caseDuCombattant, int premiereCase)
        => premiereCase == caseDuCombattant
            ? Verdict.Oui
            : Verdict.Non($"en combat, le chemin part de la case {premiereCase} et le combattant est sur la case {caseDuCombattant}");

    /// <summary>Parcours en largeur sur les cases marchables, huit voisines par case.</summary>
    private static bool Atteignable(int depart, int arrivee, Func<int, bool> marchable)
    {
        if (depart == arrivee) return true;

        var vues = new HashSet<int> { depart };
        var file = new Queue<int>();
        file.Enqueue(depart);

        while (file.Count > 0)
        {
            var (x, y) = MapGeometry.CellToPoint(file.Dequeue());
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int voisine = MapGeometry.PointToCell(x + dx, y + dy);
                    if (voisine < 0 || !marchable(voisine) || !vues.Add(voisine)) continue;
                    if (voisine == arrivee) return true;
                    file.Enqueue(voisine);
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Marchable hors combat : la liste complète lue dans le jeu (<c>map_marche_cells.json</c>, étape
    /// D1a-34) quand la carte y est. Sinon, comme avant : <c>map_walkable_cells.json</c>, qui rogne
    /// exprès les bords des cartes (pour y placer les monstres), plus les cases de la carte de combat,
    /// qui gardent toute la carte. Sans aucune donnée : marchable.
    /// </summary>
    public static bool Marchable(long carte, int c)
    {
        if (MapManager.RoleplayCells.TryGetValue(carte, out var complete)) return complete.Contains(c);

        bool connue = MapManager.WalkableCells.TryGetValue(carte, out var roleplay);
        var combat = MapManager.FightWalkableCells.TryGetValue(carte, out var f) ? f : null;
        if (!connue && combat == null) return true;
        return (roleplay != null && roleplay.Contains(c)) || (combat != null && combat.Contains(c));
    }

    /// <summary>Le contrôle branché dans <c>WorldMoveHandler</c> (jrw hors combat).</summary>
    public static bool Accepte(long carte, IReadOnlyList<long> cases)
    {
        var liste = new List<int>(cases.Count);
        foreach (long c in cases) liste.Add((int)c);
        if (!Triches.Juger("Marche", Chemin(SessionContext.State.CellId, liste, c => Marchable(carte, c),
                                                 c => Managers.CasesTraversables.Contient(carte, c))))
            return false;

        // La vitesse (étape D1a-44) : un nouveau chemin part de la fin du précédent, donc le
        // précédent doit avoir eu le temps d'être marché.
        var etat = SessionContext.State;
        var maintenant = DateTime.UtcNow;
        long msParCase = Reglages.ReglagesServeur.Entier(ReglagesControles.VitesseMarche);
        if (!Triches.Juger("Vitesse", Vitesse(etat.DernierCheminUtc, etat.DernierCheminCases, maintenant, msParCase)))
            return false;
        etat.DernierCheminUtc = maintenant;
        etat.DernierCheminCases = Longueur(liste);
        return true;
    }

    /// <summary>
    /// Le chemin précédent (parti à <paramref name="debut"/>, <paramref name="cases"/> cases) a-t-il
    /// pu être marché ? Au plus vite, une case prend <paramref name="msParCase"/> ms (0 = pas de
    /// contrôle). Le jeu court à 150 ms la case au mieux : la valeur réglée laisse de la marge.
    /// </summary>
    public static Verdict Vitesse(DateTime? debut, int cases, DateTime maintenant, long msParCase)
    {
        if (msParCase <= 0 || debut == null || cases <= 0) return Verdict.Oui;
        double ecoule = (maintenant - debut.Value).TotalMilliseconds;
        double minimum = cases * (double)msParCase;
        return ecoule >= minimum
            ? Verdict.Oui
            : Verdict.Non($"{cases} case(s) marchée(s) en {ecoule:0} ms, il en faut au moins {minimum:0}");
    }

    /// <summary>Les cases d'un chemin donné en points clés : la plus grande des deux distances, segment par segment.</summary>
    public static int Longueur(IReadOnlyList<int> cases)
    {
        int total = 0;
        for (int i = 1; i < cases.Count; i++)
        {
            var (x1, y1) = MapGeometry.CellToPoint(cases[i - 1]);
            var (x2, y2) = MapGeometry.CellToPoint(cases[i]);
            total += Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1));
        }
        return total;
    }
}
