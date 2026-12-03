using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using Astresang.Server.Network;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Le classement des Songes infinis (étape D1b-285) : la meilleure Fin du rêve de chaque personnage.
    /// </summary>
    /// <remarks>
    /// Ce que l'onglet du client affiche, lu dans le client 3.6.10.11 (InfiniteDreamLadderTabUI.SetCommonInfos) :
    /// le rang, le nom, l'intensité, la vague, le tour global et la date. Le classement officiel range par
    /// intensité, puis par vague, puis par tour (le haut du classement : « Cauchemar III, vague 28, tour 7 ») ;
    /// à égalité, le plus petit tour passe devant, puis le plus ancien. Rien ne dit une remise à zéro par
    /// semaine ou par saison : aucune ici.
    ///
    /// La table <c>LadderSonges</c> (world.db) est créée ici, pas dans DatabaseManager : une ligne par
    /// personnage, remplacée seulement par mieux.
    /// </remarks>
    public static class DreamLadder
    {
        /// <summary>Combien de lignes la liste envoie au plus (supposé : le client fait défiler la liste).</summary>
        public const int ListSize = 100;

        /// <summary>Une entrée, sans rang : ce que le serveur garde.</summary>
        public sealed record Entry(long CharacterId, string Name, int Breed, int Sex, int Level,
                                   int Intensity, int Wave, int Turn, DateTime Date);

        /// <summary>Vrai si <paramref name="a"/> est meilleure que <paramref name="b"/> (code pur, testé).</summary>
        public static bool Better(Entry a, Entry b) => Compare(a, b) < 0;

        /// <summary>L'ordre du classement : intensité, vague (décroissantes), tour (croissant), date (la plus ancienne).</summary>
        public static int Compare(Entry a, Entry b)
        {
            int c = b.Intensity.CompareTo(a.Intensity);
            if (c != 0) return c;
            c = b.Wave.CompareTo(a.Wave);
            if (c != 0) return c;
            c = a.Turn.CompareTo(b.Turn);
            if (c != 0) return c;
            return a.Date.CompareTo(b.Date);
        }

        /// <summary>Range des entrées et leur donne leur rang (1 en tête). Code pur, testé.</summary>
        public static List<DreamProtocol.LadderLine> Rank(IEnumerable<Entry> entries)
        {
            var sorted = entries.ToList();
            sorted.Sort(Compare);
            return sorted.Select((e, i) => new DreamProtocol.LadderLine(i + 1, e.CharacterId, e.Name, e.Breed, e.Sex,
                                                                        e.Level, e.Intensity, e.Wave, e.Turn, e.Date)).ToList();
        }

        // ─── La base ─────────────────────────────────────────────────────────────────

        /// <summary>La base du classement ; les tests en donnent une autre.</summary>
        internal static string ConnectionString = DatabaseManager.WorldConnectionString;

        private static string? _prete;

        private static SqliteConnection Open()
        {
            var c = new SqliteConnection(ConnectionString);
            c.Open();
            if (_prete != ConnectionString)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"CREATE TABLE IF NOT EXISTS LadderSonges (
                        CharacterId INTEGER PRIMARY KEY,
                        Name TEXT NOT NULL,
                        Breed INTEGER NOT NULL,
                        Sex INTEGER NOT NULL,
                        Level INTEGER NOT NULL,
                        Intensity INTEGER NOT NULL,
                        Wave INTEGER NOT NULL,
                        Turn INTEGER NOT NULL,
                        Date TEXT NOT NULL);";
                cmd.ExecuteNonQuery();
                _prete = ConnectionString;
            }
            return c;
        }

        /// <summary>Toutes les entrées.</summary>
        public static List<Entry> All()
        {
            var list = new List<Entry>();
            try
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT CharacterId, Name, Breed, Sex, Level, Intensity, Wave, Turn, Date FROM LadderSonges;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    list.Add(new Entry(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4),
                                       r.GetInt32(5), r.GetInt32(6), r.GetInt32(7),
                                       DateTime.TryParse(r.GetString(8), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)
                                           ? d : DateTime.UtcNow));
            }
            catch (Exception ex) { Console.WriteLine($"[Songes] Classement illisible : {ex.Message}"); }
            return list;
        }

        /// <summary>
        /// Note une Fin du rêve : gardée si c'est la première du personnage ou si elle fait mieux. Rend vrai si
        /// elle est gardée.
        /// </summary>
        public static bool Record(Entry e)
        {
            try
            {
                var had = All().FirstOrDefault(x => x.CharacterId == e.CharacterId);
                if (had != null && !Better(e, had))
                {
                    Console.WriteLine($"[Songes] Classement : {e.Name} ({e.CharacterId}) garde sa meilleure Fin du rêve " +
                                      $"(intensité {had.Intensity}, vague {had.Wave}, tour {had.Turn}).");
                    return false;
                }
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"INSERT OR REPLACE INTO LadderSonges
                    (CharacterId, Name, Breed, Sex, Level, Intensity, Wave, Turn, Date)
                    VALUES ($id, $n, $b, $s, $l, $i, $w, $t, $d);";
                cmd.Parameters.AddWithValue("$id", e.CharacterId);
                cmd.Parameters.AddWithValue("$n", e.Name);
                cmd.Parameters.AddWithValue("$b", e.Breed);
                cmd.Parameters.AddWithValue("$s", e.Sex);
                cmd.Parameters.AddWithValue("$l", e.Level);
                cmd.Parameters.AddWithValue("$i", e.Intensity);
                cmd.Parameters.AddWithValue("$w", e.Wave);
                cmd.Parameters.AddWithValue("$t", e.Turn);
                cmd.Parameters.AddWithValue("$d", e.Date.ToUniversalTime().ToString("o"));
                cmd.ExecuteNonQuery();
                Console.WriteLine($"[Songes] Classement : {e.Name} ({e.CharacterId}) en intensité {e.Intensity}, " +
                                  $"vague {e.Wave}, tour {e.Turn}.");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Songes] Classement non noté pour {e.CharacterId} : {ex.Message}");
                return false;
            }
        }

        /// <summary>Le haut du classement.</summary>
        public static List<DreamProtocol.LadderLine> Top(int n = ListSize) => Rank(All()).Take(n).ToList();

        /// <summary>La ligne d'un personnage, avec son rang, ou null.</summary>
        public static DreamProtocol.LadderLine? Of(long characterId)
            => Rank(All()).FirstOrDefault(l => l.CharacterId == characterId);

        /// <summary>Les lignes dont le nom contient ce texte (sans casse).</summary>
        public static List<DreamProtocol.LadderLine> Search(string name)
            => Rank(All()).Where(l => l.Name.Contains(name ?? "", StringComparison.OrdinalIgnoreCase)).Take(ListSize).ToList();
    }
}
