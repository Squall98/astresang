using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// La salle atteinte dans un donjon, gardée pour y revenir sans nouvelle clef (étape D1a-23,
    /// décisions S4.10, VJ.13, MA.16).
    /// </summary>
    /// <remarks>
    /// <b>Comme l'officiel</b> (devblog « sauvegarde de progression en donjon ») : un seul point par
    /// donjon et par personnage, la salle où il est arrivé ; le gardien de l'entrée propose
    /// « Retomar … donde la dejaste » et l'y ramène sans rien prendre. La clef n'est vraiment
    /// « dépensée » qu'à la mort du boss : c'est là que le point s'efface. Rentrer avec une clef ou
    /// le trousseau repart de la première salle et remplace le point.
    ///
    /// Sans limite de temps chez Ankama ; le réglage <c>donjon.reprise_heures</c> permet la règle
    /// de secours de MA.16 (1 h). Une défaite en première salle garde aussi la reprise (S4.10 : la
    /// clef ne part qu'au boss), là où Altérya redemandait une clef.
    ///
    /// En groupe (étape D1b-08) : <b>comme l'officiel</b>, chacun garde SA salle (le forum officiel,
    /// « sauvegarde de progression en donjon » : les points des membres ne se mélangent pas). Après
    /// une défaite à plusieurs, chaque joueur sort à l'entrée et reprend à sa propre salle ; une
    /// victoire note la salle suivante pour chaque gagnant (FightRewards, une fois par joueur), et
    /// la mort du boss efface le point de chacun. La règle de secours de MA.16 (« la salle la moins
    /// avancée des membres ») n'est donc pas appliquée.
    /// </remarks>
    public static class SalleAtteinte
    {
        /// <summary>Note que ce personnage est arrivé dans cette salle.</summary>
        public static void Noter(long personnage, int donjon, long salle, DateTime maintenant)
            => Noter(DatabaseManager.WorldConnectionString, personnage, donjon, salle, maintenant);

        internal static void Noter(string connexion, long personnage, int donjon, long salle, DateTime maintenant)
        {
            if (personnage <= 0 || donjon <= 0 || salle == 0) return;
            try
            {
                using var c = Ouvrir(connexion);
                using var cmd = c.CreateCommand();
                cmd.CommandText =
                    "INSERT INTO DonjonProgression (CharacterId, DungeonId, SalleMapId, Le) VALUES ($p, $d, $s, $l) " +
                    "ON CONFLICT (CharacterId, DungeonId) DO UPDATE SET SalleMapId = $s, Le = $l;";
                cmd.Parameters.AddWithValue("$p", personnage);
                cmd.Parameters.AddWithValue("$d", donjon);
                cmd.Parameters.AddWithValue("$s", salle);
                cmd.Parameters.AddWithValue("$l", maintenant.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Donjon] Impossible de noter la salle atteinte : {ex.Message}");
            }
        }

        /// <summary>
        /// La salle où reprendre, ou 0 : rien de gardé, garde expirée, ou salle qui n'est plus une
        /// salle de ce donjon.
        /// </summary>
        public static long Lire(long personnage, DungeonManager.Dungeon donjon, DateTime maintenant)
            => Lire(DatabaseManager.WorldConnectionString, personnage, donjon, maintenant,
                    Reglages.ReglagesServeur.Entier("donjon.reprise_heures"));

        internal static long Lire(string connexion, long personnage, DungeonManager.Dungeon donjon,
                                  DateTime maintenant, long heuresDeGarde)
        {
            if (personnage <= 0 || donjon == null) return 0;
            try
            {
                using var c = Ouvrir(connexion);
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT SalleMapId, Le FROM DonjonProgression WHERE CharacterId = $p AND DungeonId = $d;";
                cmd.Parameters.AddWithValue("$p", personnage);
                cmd.Parameters.AddWithValue("$d", donjon.Id);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return 0;

                long salle = r.GetInt64(0);
                if (!donjon.Rooms.Contains(salle)) return 0;

                if (heuresDeGarde > 0
                    && DateTime.TryParse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.None, out var le)
                    && maintenant - le > TimeSpan.FromHours(heuresDeGarde))
                    return 0;

                return salle;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Donjon] Lecture impossible de la salle atteinte : {ex.Message}");
                return 0;
            }
        }

        /// <summary>Le boss est mort : la clef est dépensée pour de bon, le point s'efface.</summary>
        public static void Effacer(long personnage, int donjon)
            => Effacer(DatabaseManager.WorldConnectionString, personnage, donjon);

        internal static void Effacer(string connexion, long personnage, int donjon)
        {
            if (personnage <= 0 || donjon <= 0) return;
            try
            {
                using var c = Ouvrir(connexion);
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DELETE FROM DonjonProgression WHERE CharacterId = $p AND DungeonId = $d;";
                cmd.Parameters.AddWithValue("$p", personnage);
                cmd.Parameters.AddWithValue("$d", donjon);
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Donjon] Impossible d'effacer la salle atteinte : {ex.Message}");
            }
        }

        /// <summary>Le numéro (1, 2, 3…) de cette salle dans son donjon, pour le journal.</summary>
        public static int Numero(DungeonManager.Dungeon donjon, long salle) => donjon.Rooms.IndexOf(salle) + 1;

        private static SqliteConnection Ouvrir(string connexion)
        {
            var c = new SqliteConnection(connexion);
            c.Open();
            using var create = c.CreateCommand();
            create.CommandText =
                "CREATE TABLE IF NOT EXISTS DonjonProgression (" +
                " CharacterId INTEGER NOT NULL, DungeonId INTEGER NOT NULL, SalleMapId INTEGER NOT NULL, Le TEXT NOT NULL," +
                " PRIMARY KEY (CharacterId, DungeonId));";
            create.ExecuteNonQuery();
            return c;
        }
    }
}
