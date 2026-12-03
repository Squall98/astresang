using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Admin.Carte
{
    /// <summary>Une carte du jeu telle que la page « Carte et plan tactique » la voit.</summary>
    internal sealed record CarteConnue(long Id, int X, int Y, int Zone, bool Exterieur, int Monde);

    /// <summary>
    /// Ce que le serveur sait des cartes, lu dans sa mémoire (<see cref="MapManager"/>) et une fois dans <c>world.db</c>
    /// (le monde de chaque carte, <c>MapTemplates.Data › worldMap</c>, que <see cref="MapInfo"/> ne garde pas).
    /// Chaque morceau est remplaçable : les tests mettent les leurs.
    /// </summary>
    internal static class SourceCarte
    {
        /// <summary>Toutes les cartes connues (lues une fois, gardées).</summary>
        internal static Func<IReadOnlyDictionary<long, CarteConnue>> Cartes = () => ToutesLesCartes.Value;

        /// <summary>Les cases où l'on marche hors combat (la carte entière, bords compris).</summary>
        internal static Func<long, IReadOnlyCollection<int>> Marche = carte =>
            MapManager.RoleplayCells.TryGetValue(carte, out var rp) && rp.Count > 0 ? rp
            : MapManager.WalkableCells.TryGetValue(carte, out var w) ? w : Array.Empty<int>();

        /// <summary>Les cases praticables en combat.</summary>
        internal static Func<long, IReadOnlyCollection<int>> Combat = carte =>
            MapManager.FightWalkableCells.TryGetValue(carte, out var f) ? f : Array.Empty<int>();

        /// <summary>Les cases qui coupent la ligne de vue.</summary>
        internal static Func<long, IReadOnlyCollection<int>> Opaques = carte =>
            MapManager.LosBlockingCells.TryGetValue(carte, out var b) ? b : Array.Empty<int>();

        /// <summary>Les cartes d'à côté : haut, droite, bas, gauche (0 : aucune).</summary>
        internal static Func<long, long[]> Voisines = carte =>
            MapManager.ScrollActions.TryGetValue(carte, out var s)
                ? new[] { s.TopMapId, s.RightMapId, s.BottomMapId, s.LeftMapId }
                : new long[4];

        /// <summary>Le nom d'une sous-zone, en français.</summary>
        internal static Func<int, string> NomZone = zone => zone > 0 ? DatabaseManager.GetSubAreaName(zone, "fr") ?? "" : "";

        private static readonly Lazy<IReadOnlyDictionary<long, CarteConnue>> ToutesLesCartes = new(Lire);

        private static IReadOnlyDictionary<long, CarteConnue> Lire()
        {
            var d = new Dictionary<long, CarteConnue>();
            try
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT p.MapId, p.PosX, p.PosY, p.SubAreaId, p.Outdoor, t.Data FROM MapPositions p LEFT JOIN MapTemplates t ON t.Id = p.MapId;";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    int monde = 0;
                    if (!r.IsDBNull(5))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(r.GetString(5));
                            if (doc.RootElement.TryGetProperty("worldMap", out var w) && w.TryGetInt32(out int n)) monde = n;
                        }
                        catch (JsonException) { }
                    }
                    long id = r.GetInt64(0);
                    d[id] = new CarteConnue(id, r.GetInt32(1), r.GetInt32(2), r.IsDBNull(3) ? 0 : r.GetInt32(3),
                        !r.IsDBNull(4) && r.GetInt32(4) == 1, monde);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Carte] Lecture des cartes impossible : {ex.Message}");
            }
            return d;
        }

        /// <summary>
        /// Une carte par coordonnées dans un monde : d'extérieur d'abord, puis celle dont les voisines sont bien aux
        /// coordonnées d'à côté (les copies d'événement et les planques ne le sont pas), puis le plus petit numéro.
        /// </summary>
        internal static List<CarteConnue> UneParCoordonnees(int monde)
        {
            var toutes = Cartes();
            int Bonnes(CarteConnue c)
            {
                var v = Voisines(c.Id);
                var attendues = new[] { (c.X, c.Y - 1), (c.X + 1, c.Y), (c.X, c.Y + 1), (c.X - 1, c.Y) };
                int n = 0;
                for (int i = 0; i < 4; i++)
                    if (v[i] > 0 && toutes.TryGetValue(v[i], out var o) && (o.X, o.Y) == attendues[i]) n++;
                return n;
            }
            return toutes.Values.Where(c => c.Monde == monde)
                .GroupBy(c => (c.X, c.Y))
                .Select(g => g.OrderByDescending(c => c.Exterieur).ThenByDescending(Bonnes).ThenBy(c => c.Id).First())
                .OrderBy(c => c.Y).ThenBy(c => c.X)
                .ToList();
        }
    }
}
