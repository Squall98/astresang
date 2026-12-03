using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Journaux.Combats
{
    public static partial class BancRejeu
    {
        /// <summary>
        /// D1b-309b : un monstre qui n'est boss d'aucun donjon (quête, événement, gardien) se joue avec son groupe réel,
        /// comme dans le jeu : un des groupes de <c>MapMobs</c> (world.db, tirée du client) où il se trouve.
        /// </summary>
        private static readonly Lazy<Dictionary<int, List<int[]>>> GroupesDuClient = new(() =>
        {
            var parMonstre = new Dictionary<int, List<int[]>>();
            using var c = new Microsoft.Data.Sqlite.SqliteConnection(Paths.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT MembersJson FROM MapMobs";
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                if (r.IsDBNull(0)) continue;
                using var doc = JsonDocument.Parse(r.GetString(0));
                int[] membres = doc.RootElement.EnumerateArray()
                    .Where(e => e.TryGetProperty("id", out _)).Select(e => e.GetProperty("id").GetInt32()).ToArray();
                foreach (int m in membres.Distinct())
                {
                    if (!parMonstre.TryGetValue(m, out var liste)) parMonstre[m] = liste = new();
                    liste.Add(membres);
                }
            }
            return parMonstre;
        });

        /// <summary>
        /// D1b-309b : le groupe à poser pour ce monstre, lui en premier. Parmi les groupes où il a de la compagnie :
        /// le plus d'espèces différentes, puis le plus de membres, puis le plus fréquent (le premier dans l'ordre
        /// à égalité). Sans compagnie nulle part, le plus grand groupe où il est ;
        /// absent de tout groupe, lui seul.
        /// </summary>
        internal static List<int> ChoisirGroupe(int monstre, IEnumerable<int[]> groupes)
        {
            var siens = groupes.Where(g => g.Contains(monstre))
                .Select(g => g.OrderBy(x => x).ToArray())
                .GroupBy(g => string.Join(",", g))
                .Select(p => (Membres: p.First(), Fois: p.Count()))
                .ToList();
            if (siens.Count == 0) return new List<int> { monstre };
            var choisi = siens
                .OrderByDescending(g => g.Membres.Distinct().Count())
                .ThenByDescending(g => g.Membres.Length)
                .ThenByDescending(g => g.Fois)
                .ThenBy(g => string.Join(",", g.Membres), StringComparer.Ordinal)
                .First().Membres.ToList();
            choisi.Remove(monstre);
            choisi.Insert(0, monstre);
            return choisi;
        }

        internal static List<int> GroupeReel(int monstre)
            => ChoisirGroupe(monstre, GroupesDuClient.Value.GetValueOrDefault(monstre) ?? new List<int[]>());
    }
}
