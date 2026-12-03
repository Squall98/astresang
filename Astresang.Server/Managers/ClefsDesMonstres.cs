using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les clefs de donjon qui tombent des monstres (étape D1a-23, décisions S4.11, S4.13, MA.17).
    /// </summary>
    /// <remarks>
    /// Ankama n'en fait tomber aucune ; c'est un ajout d'Altérya, repris avec la formule d'Astresang :
    /// <list type="bullet">
    /// <item><b>Un tirage par joueur et par combat</b> (MA.17 : « chacun tire »,
    /// comme une ressource) : 2 % + 0,5 % par monstre du groupe, 5 % au plus. En groupe, personne
    /// n'en a plus qu'en solo.</item>
    /// <item><b>Hors taux de butin et hors bonus</b> : ni le ×1,5, ni les événements, ni la
    /// prospection, ni les bonus personnels (S4.13).</item>
    /// <item><b>Sur les monstres de la sous-zone de l'entrée du donjon</b> (comme
    /// Altérya), jamais dans le donjon lui-même. Plusieurs donjons dans la même sous-zone : toujours
    /// un seul tirage, et la clef est celle de l'un d'eux, au hasard.</item>
    /// </list>
    /// Les lignes de clef qui restaient dans les tables de butin des monstres (4 sans condition sur
    /// la base de V27) sont écartées du butin ordinaire : elles auraient profité du ×1,5.
    /// </remarks>
    public static class ClefsDesMonstres
    {
        /// <summary>Le type d'objet « Clef » du client.</summary>
        public const int TypeClef = 84;

        private static HashSet<int>? _clefs;
        private static Dictionary<int, List<int>>? _parSousZone;
        private static readonly object _verrou = new object();

        /// <summary>La chance d'une clef pour un combat, en %, d'après les réglages.</summary>
        public static double Chance(int monstres)
            => Chance(monstres,
                      Reglages.ReglagesServeur.Entier("clefs.chance_base"),
                      Reglages.ReglagesServeur.Entier("clefs.chance_par_monstre"),
                      Reglages.ReglagesServeur.Entier("clefs.chance_max"));

        /// <summary>La formule seule : réglages en dixièmes de %, résultat en %.</summary>
        public static double Chance(int monstres, long baseDixiemes, long parMonstreDixiemes, long maxDixiemes)
        {
            if (monstres <= 0) return 0;
            long dixiemes = Math.Min(maxDixiemes, baseDixiemes + parMonstreDixiemes * monstres);
            return Math.Max(0, dixiemes) / 10.0;
        }

        /// <summary>
        /// Le tirage seul : la clef gagnée parmi celles de la zone, ou 0. <paramref name="tirage"/>
        /// est un nombre dans [0, 100), <paramref name="lequel"/> un nombre dans [0, 1).
        /// </summary>
        public static int Tirer(IReadOnlyList<int> clefsDeLaZone, double chance, double tirage, double lequel)
        {
            if (clefsDeLaZone == null || clefsDeLaZone.Count == 0) return 0;
            if (tirage >= chance) return 0;
            int i = Math.Clamp((int)(lequel * clefsDeLaZone.Count), 0, clefsDeLaZone.Count - 1);
            return clefsDeLaZone[i];
        }

        /// <summary>Si cet objet est une clef (type 84) : elles n'ont rien à faire dans le butin ordinaire.</summary>
        public static bool EstUneClef(int objet) => Clefs().Contains(objet);

        /// <summary>
        /// Les clefs que peut donner un combat sur cette carte : celles des donjons dont l'entrée est
        /// dans la même sous-zone. Vide dans une salle de donjon.
        /// </summary>
        public static IReadOnlyList<int> DeLaZone(long carte)
        {
            if (carte == 0 || DungeonManager.IsRoom(carte)) return Array.Empty<int>();
            int sousZone = DatabaseManager.SubAreaOfMap(carte);
            if (sousZone == 0) return Array.Empty<int>();
            return ParSousZone().TryGetValue(sousZone, out var clefs) ? clefs : (IReadOnlyList<int>)Array.Empty<int>();
        }

        /// <summary>La clef propre d'un donjon (la première de type « Clef » qu'il demande), ou 0.</summary>
        public static int ClefDe(DungeonManager.Dungeon donjon, ISet<int> clefs)
        {
            foreach (var (objet, _) in donjon.Required)
                if (clefs.Contains(objet)) return objet;
            return 0;
        }

        /// <summary>Oublie les tables : à rappeler si les donjons sont rechargés.</summary>
        public static void Oublier()
        {
            lock (_verrou) { _clefs = null; _parSousZone = null; }
        }

        private static Dictionary<int, List<int>> ParSousZone()
        {
            lock (_verrou)
            {
                if (_parSousZone != null) return _parSousZone;
                var clefs = Clefs();
                var table = new Dictionary<int, List<int>>();
                foreach (var donjon in DungeonManager.All.Values)
                {
                    int clef = ClefDe(donjon, clefs);
                    if (clef == 0 || donjon.EntranceMapId == 0) continue;
                    int sousZone = DatabaseManager.SubAreaOfMap(donjon.EntranceMapId);
                    if (sousZone == 0) continue;
                    if (!table.TryGetValue(sousZone, out var liste)) table[sousZone] = liste = new List<int>();
                    if (!liste.Contains(clef)) liste.Add(clef);
                }
                if (DungeonManager.IsLoaded) _parSousZone = table;
                Console.WriteLine($"[Donjon] Clefs sur les monstres : {table.Values.Sum(l => l.Count)} " +
                                  $"clef(s) dans {table.Count} sous-zone(s).");
                return table;
            }
        }

        private static HashSet<int> Clefs()
        {
            lock (_verrou)
            {
                if (_clefs != null) return _clefs;
                var clefs = new HashSet<int>();
                try
                {
                    using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "SELECT Id FROM ItemTemplates WHERE Type = $t;";
                    cmd.Parameters.AddWithValue("$t", TypeClef);
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) clefs.Add(r.GetInt32(0));
                    _clefs = clefs;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Donjon] Impossible de lire les clefs : {ex.Message}");
                }
                return clefs;
            }
        }
    }
}
