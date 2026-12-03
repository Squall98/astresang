using System.Collections.Concurrent;
using Astresang.World.Maps;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Le lancer d'un sort : la ligne de vue et le « en ligne », que le serveur ne vérifiait pas pour le
/// joueur (l'IA des monstres, elle, les respectait : <c>MonsterTactics.cs</c>). Même règle que l'IA,
/// pour que les deux camps jouent avec la même géométrie : les obstacles de la carte de combat,
/// pas les combattants, et pas de ligne de vue à exiger au contact.
/// </summary>
public static class ControleSorts
{
    private static readonly ConcurrentDictionary<int, (bool Vue, bool Ligne)> regles = new();

    public static Verdict Lancer(int depuis, int vers, bool exigeVue, bool enLigne, HashSet<int>? obstacles,
                                 bool enDiagonale = false)
    {
        // Étape D1b-233 : un sort « en ligne et en diagonale » (139 grades du client 3.6 : Pivot, Boussole,
        // Exode…) se lance sur l'une OU l'autre ; il était refusé en diagonale. Un sort « en diagonale »
        // seul (141 grades : Fente…) n'était pas contrôlé du tout.
        if (enLigne && enDiagonale)
        {
            if (!EnLigne(depuis, vers) && !EnDiagonale(depuis, vers))
                return Verdict.Non($"sort « en ligne ou en diagonale » lancé de la case {depuis} vers la case {vers}, ni en ligne ni en diagonale");
        }
        else if (enLigne && !EnLigne(depuis, vers))
            return Verdict.Non($"sort « en ligne » lancé de la case {depuis} vers la case {vers}, qui n'est pas en ligne");
        else if (enDiagonale && !EnDiagonale(depuis, vers))
            return Verdict.Non($"sort « en diagonale » lancé de la case {depuis} vers la case {vers}, qui n'est pas en diagonale");

        if (exigeVue && MapGeometry.Distance(depuis, vers) > 1
            && !MapGeometry.HasLineOfSight(depuis, vers, obstacles ?? new HashSet<int>()))
            return Verdict.Non($"pas de ligne de vue de la case {depuis} vers la case {vers}");

        return Verdict.Oui;
    }

    /// <summary>Sur une diagonale du plateau (autant de pas sur les deux axes), la case elle-même comprise.</summary>
    public static bool EnDiagonale(int a, int b)
    {
        var (ax, ay) = MapGeometry.CellToPoint(a);
        var (bx, by) = MapGeometry.CellToPoint(b);
        return Math.Abs(ax - bx) == Math.Abs(ay - by);
    }

    /// <summary>Même rangée ou même colonne du plateau.</summary>
    public static bool EnLigne(int a, int b)
    {
        var (ax, ay) = MapGeometry.CellToPoint(a);
        var (bx, by) = MapGeometry.CellToPoint(b);
        return ax == bx || ay == by;
    }

    /// <summary>
    /// Le contrôle branché dans <c>FightHandler.CastAsync</c>. <paramref name="niveauDeSort"/> est
    /// la ligne de <c>SpellLevels</c> (son Id) ; un coup d'arme (0) n'est pas contrôlé ici.
    /// </summary>
    public static bool Accepte(long carteDeCombat, int depuis, int vers, int sort, int niveauDeSort,
                               bool sansVue = false, bool sansLigne = false)
    {
        if (niveauDeSort <= 0) return true;
        var (vue, ligne) = Regles(niveauDeSort);
        return Triches.Juger($"Sort {sort}",
            Lancer(depuis, vers, vue && !sansVue, ligne && !sansLigne, MapManager.GetLosBlockers(carteDeCombat),
                   enDiagonale: !sansLigne && PorteeEnDiagonale.EnDiagonale(niveauDeSort)));
    }

    /// <summary>CastTestLos et CastInLine du grade. Sans donnée : ligne de vue exigée, pas de ligne.</summary>
    public static (bool Vue, bool Ligne) Regles(int niveauDeSort)
    {
        if (regles.TryGetValue(niveauDeSort, out var connues)) return connues;

        var lues = (Vue: true, Ligne: false);
        try
        {
            using var connexion = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            connexion.Open();
            using var commande = connexion.CreateCommand();
            commande.CommandText = "SELECT CastTestLos, CastInLine FROM SpellLevels WHERE Id = $id;";
            commande.Parameters.AddWithValue("$id", niveauDeSort);
            using var lecteur = commande.ExecuteReader();
            if (lecteur.Read())
            {
                lues = (lecteur.IsDBNull(0) || lecteur.GetInt64(0) != 0,
                        !lecteur.IsDBNull(1) && lecteur.GetInt64(1) != 0);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Triche] Règles du grade de sort {niveauDeSort} illisibles : {ex.Message}");
        }

        regles[niveauDeSort] = lues;
        return lues;
    }
}
