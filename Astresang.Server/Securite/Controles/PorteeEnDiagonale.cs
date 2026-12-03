using System.Collections.Concurrent;
using Astresang.World.Maps;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Étape D1b-248 : la portée d'un sort « lancer en diagonale » (<c>SpellLevels.CastInDiagonal</c>)
/// se compte en pas de diagonale, pas en cases.
/// </summary>
/// <remarks>
/// Le serveur mesurait toute portée en distance de cases (|dx| + |dy|). Une case en diagonale à un
/// pas est à deux cases : Fente du Forgelance (portée 1 à 1, en diagonale seulement) ne pouvait
/// donc se lancer sur aucune case, et le banc comme le bot la notaient « refusée sur toutes les
/// cibles ». Les données du client tranchent : 21 grades de sorts « en diagonale seulement » ont
/// une portée de 1 à 1, ce qui ne laisse aucune case si la portée se compte en cases ; en pas de
/// diagonale, ce sont les quatre cases d'angle. Hors diagonale (ou sort qui n'est pas « en
/// diagonale »), rien ne change.
/// </remarks>
public static class PorteeEnDiagonale
{
    private static readonly ConcurrentDictionary<int, bool> diagonales = new();

    /// <summary>La distance qui se compare à la portée du grade <paramref name="niveauDeSort"/>.</summary>
    public static int Distance(int niveauDeSort, int depuis, int vers)
        => Mesurer(EnDiagonale(niveauDeSort), depuis, vers);

    /// <summary>La règle seule : en pas de diagonale si le sort l'est et la case est sur une diagonale.</summary>
    public static int Mesurer(bool sortEnDiagonale, int depuis, int vers)
    {
        int cases = MapGeometry.Distance(depuis, vers);
        if (!sortEnDiagonale || !MapGeometry.IsValid(depuis) || !MapGeometry.IsValid(vers)) return cases;
        var (ax, ay) = MapGeometry.CellToPoint(depuis);
        var (bx, by) = MapGeometry.CellToPoint(vers);
        int dx = Math.Abs(ax - bx), dy = Math.Abs(ay - by);
        return dx == dy ? dx : cases;
    }

    /// <summary>CastInDiagonal du grade ; sans donnée, non.</summary>
    public static bool EnDiagonale(int niveauDeSort)
    {
        if (niveauDeSort <= 0) return false;
        if (diagonales.TryGetValue(niveauDeSort, out bool connue)) return connue;
        bool lue = false;
        try
        {
            using var connexion = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            connexion.Open();
            using var commande = connexion.CreateCommand();
            commande.CommandText = "SELECT CastInDiagonal FROM SpellLevels WHERE Id = $id;";
            commande.Parameters.AddWithValue("$id", niveauDeSort);
            var valeur = commande.ExecuteScalar();
            lue = valeur is long n && n != 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Triche] Diagonale du grade de sort {niveauDeSort} illisible : {ex.Message}");
        }
        diagonales[niveauDeSort] = lue;
        return lue;
    }
}
