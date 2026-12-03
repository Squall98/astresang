using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>Une ligne de la table des cotes : un personnage, un mode (1, 2 ou 3 par camp), une saison.</summary>
    internal sealed record CoteKolizeum(long Personnage, int Mode, int Saison, int Cote, int Ligue,
                                        int Victoires, int Defaites, int Meilleure, long MisAJour)
    {
        /// <summary>Le jour (aaaammjj, UTC) des compteurs du jour (étape D1b-279).</summary>
        internal int Jour { get; init; }
        internal int VictoiresJour { get; init; }
        internal int CombatsJour { get; init; }

        /// <summary>Les compteurs du jour, remis à zéro si <paramref name="jour"/> n'est pas le leur.</summary>
        internal (int Victoires, int Combats) DuJour(int jour) => jour == Jour ? (VictoiresJour, CombatsJour) : (0, 0);
    }

    /// <summary>
    /// La table des cotes du Kolizéum, <c>ArenaRatings</c> dans world.db (étape D1b-278), créée par le module
    /// et non par DatabaseManager.
    /// </summary>
    internal static class MagasinLigues
    {
        internal static void Initialiser(SqliteConnection connexion)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = """
                CREATE TABLE IF NOT EXISTS ArenaRatings (
                    CharacterId INTEGER NOT NULL,
                    Mode INTEGER NOT NULL,
                    Season INTEGER NOT NULL,
                    Rating INTEGER NOT NULL,
                    League INTEGER NOT NULL,
                    Wins INTEGER NOT NULL DEFAULT 0,
                    Losses INTEGER NOT NULL DEFAULT 0,
                    Best INTEGER NOT NULL DEFAULT 0,
                    UpdatedAt INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (CharacterId, Mode, Season)
                );
                CREATE INDEX IF NOT EXISTS ArenaRatingsClassement ON ArenaRatings (Season, Mode, Rating DESC);
                CREATE TABLE IF NOT EXISTS ArenaSeasons (
                    Season INTEGER PRIMARY KEY,
                    ClosedAt INTEGER NOT NULL,
                    Forced INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS ArenaSeasonRewards (
                    CharacterId INTEGER NOT NULL,
                    Season INTEGER NOT NULL,
                    League INTEGER NOT NULL,
                    ItemId INTEGER NOT NULL,
                    Quantity INTEGER NOT NULL,
                    Ornament INTEGER NOT NULL DEFAULT 0,
                    GivenAt INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (CharacterId, Season)
                );
                """;
            sql.ExecuteNonQuery();
            // Étape D1b-279 : les compteurs du jour (fiche du jeu, lty), ajoutés à une table déjà là.
            foreach (var (colonne, type) in new[] { ("DayKey", "INTEGER NOT NULL DEFAULT 0"),
                                                    ("DayWins", "INTEGER NOT NULL DEFAULT 0"),
                                                    ("DayFights", "INTEGER NOT NULL DEFAULT 0") })
            {
                if (AColonne(connexion, "ArenaRatings", colonne)) continue;
                using var alter = connexion.CreateCommand();
                alter.CommandText = $"ALTER TABLE ArenaRatings ADD COLUMN {colonne} {type};";
                alter.ExecuteNonQuery();
            }
        }

        private static bool AColonne(SqliteConnection connexion, string table, string colonne)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = $"PRAGMA table_info({table});";
            using var l = sql.ExecuteReader();
            while (l.Read())
                if (string.Equals(l.GetString(1), colonne, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static CoteKolizeum? Lire(SqliteConnection connexion, long personnage, int mode, int saison,
                                           SqliteTransaction? tx = null)
        {
            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = """
                SELECT Rating, League, Wins, Losses, Best, UpdatedAt, DayKey, DayWins, DayFights FROM ArenaRatings
                WHERE CharacterId = $id AND Mode = $mode AND Season = $saison;
                """;
            sql.Parameters.AddWithValue("$id", personnage);
            sql.Parameters.AddWithValue("$mode", mode);
            sql.Parameters.AddWithValue("$saison", saison);
            using var l = sql.ExecuteReader();
            return l.Read()
                ? new CoteKolizeum(personnage, mode, saison, l.GetInt32(0), l.GetInt32(1), l.GetInt32(2), l.GetInt32(3),
                                   l.GetInt32(4), l.GetInt64(5))
                  { Jour = l.GetInt32(6), VictoiresJour = l.GetInt32(7), CombatsJour = l.GetInt32(8) }
                : null;
        }

        internal static void Ecrire(SqliteConnection connexion, CoteKolizeum c, SqliteTransaction? tx = null)
        {
            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = """
                INSERT INTO ArenaRatings (CharacterId, Mode, Season, Rating, League, Wins, Losses, Best, UpdatedAt,
                                          DayKey, DayWins, DayFights)
                VALUES ($id, $mode, $saison, $cote, $ligue, $v, $d, $best, $date, $jour, $vj, $cj)
                ON CONFLICT(CharacterId, Mode, Season) DO UPDATE SET
                    Rating = $cote, League = $ligue, Wins = $v, Losses = $d, Best = $best, UpdatedAt = $date,
                    DayKey = $jour, DayWins = $vj, DayFights = $cj;
                """;
            sql.Parameters.AddWithValue("$id", c.Personnage);
            sql.Parameters.AddWithValue("$mode", c.Mode);
            sql.Parameters.AddWithValue("$saison", c.Saison);
            sql.Parameters.AddWithValue("$cote", c.Cote);
            sql.Parameters.AddWithValue("$ligue", c.Ligue);
            sql.Parameters.AddWithValue("$v", c.Victoires);
            sql.Parameters.AddWithValue("$d", c.Defaites);
            sql.Parameters.AddWithValue("$best", c.Meilleure);
            sql.Parameters.AddWithValue("$date", c.MisAJour);
            sql.Parameters.AddWithValue("$jour", c.Jour);
            sql.Parameters.AddWithValue("$vj", c.VictoiresJour);
            sql.Parameters.AddWithValue("$cj", c.CombatsJour);
            sql.ExecuteNonQuery();
        }

        /// <summary>Toutes les cotes d'un personnage dans une saison (la fiche de classement).</summary>
        internal static List<CoteKolizeum> DuPersonnage(SqliteConnection connexion, long personnage, int saison)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = """
                SELECT Mode, Rating, League, Wins, Losses, Best, UpdatedAt, DayKey, DayWins, DayFights FROM ArenaRatings
                WHERE CharacterId = $id AND Season = $saison ORDER BY Mode;
                """;
            sql.Parameters.AddWithValue("$id", personnage);
            sql.Parameters.AddWithValue("$saison", saison);
            var liste = new List<CoteKolizeum>();
            using var l = sql.ExecuteReader();
            while (l.Read())
                liste.Add(new CoteKolizeum(personnage, l.GetInt32(0), saison, l.GetInt32(1), l.GetInt32(2), l.GetInt32(3),
                                           l.GetInt32(4), l.GetInt32(5), l.GetInt64(6))
                          { Jour = l.GetInt32(7), VictoiresJour = l.GetInt32(8), CombatsJour = l.GetInt32(9) });
            return liste;
        }

        /// <summary>Toutes les cotes d'un mode dans une saison, de la meilleure à la moins bonne (classement, D1b-279b).</summary>
        internal static List<CoteKolizeum> Classement(SqliteConnection connexion, int mode, int saison)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = """
                SELECT CharacterId, Rating, League, Wins, Losses, Best, UpdatedAt FROM ArenaRatings
                WHERE Mode = $mode AND Season = $saison ORDER BY Rating DESC, CharacterId;
                """;
            sql.Parameters.AddWithValue("$mode", mode);
            sql.Parameters.AddWithValue("$saison", saison);
            var liste = new List<CoteKolizeum>();
            using var l = sql.ExecuteReader();
            while (l.Read())
                liste.Add(new CoteKolizeum(l.GetInt64(0), mode, saison, l.GetInt32(1), l.GetInt32(2), l.GetInt32(3),
                                           l.GetInt32(4), l.GetInt32(5), l.GetInt64(6)));
            return liste;
        }

        /// <summary>Le rang (1 = premier) d'une cote dans son mode et sa saison.</summary>
        internal static int Rang(SqliteConnection connexion, int mode, int saison, int cote)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT COUNT(*) FROM ArenaRatings WHERE Season = $saison AND Mode = $mode AND Rating > $cote;";
            sql.Parameters.AddWithValue("$saison", saison);
            sql.Parameters.AddWithValue("$mode", mode);
            sql.Parameters.AddWithValue("$cote", cote);
            return Convert.ToInt32(sql.ExecuteScalar()) + 1;
        }

        // ─── Saisons et récompenses (étape D1b-279) ─────────────────────────────────────────────

        /// <summary>Les saisons closes : numéro → date de clôture (secondes Unix).</summary>
        internal static Dictionary<int, long> SaisonsCloses(SqliteConnection connexion)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT Season, ClosedAt FROM ArenaSeasons;";
            var d = new Dictionary<int, long>();
            using var l = sql.ExecuteReader();
            while (l.Read()) d[l.GetInt32(0)] = l.GetInt64(1);
            return d;
        }

        /// <summary>Marque une saison close ; faux si elle l'était déjà (deux clôtures ne paient jamais deux fois).</summary>
        internal static bool Clore(SqliteConnection connexion, int saison, long quand, bool forcee, SqliteTransaction? tx = null)
        {
            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = "INSERT OR IGNORE INTO ArenaSeasons (Season, ClosedAt, Forced) VALUES ($s, $q, $f);";
            sql.Parameters.AddWithValue("$s", saison);
            sql.Parameters.AddWithValue("$q", quand);
            sql.Parameters.AddWithValue("$f", forcee ? 1 : 0);
            return sql.ExecuteNonQuery() > 0;
        }

        /// <summary>Les saisons qui ont des cotes (pour clore celles que le calendrier a laissées derrière).</summary>
        internal static List<int> SaisonsJouees(SqliteConnection connexion)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT DISTINCT Season FROM ArenaRatings ORDER BY Season;";
            var liste = new List<int>();
            using var l = sql.ExecuteReader();
            while (l.Read()) liste.Add(l.GetInt32(0));
            return liste;
        }

        /// <summary>Chaque personnage de la saison et sa meilleure cote (tous modes).</summary>
        internal static List<(long Personnage, int Meilleure)> MeilleuresDeLaSaison(SqliteConnection connexion, int saison,
                                                                                  SqliteTransaction? tx = null)
        {
            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = "SELECT CharacterId, MAX(Best) FROM ArenaRatings WHERE Season = $s GROUP BY CharacterId ORDER BY CharacterId;";
            sql.Parameters.AddWithValue("$s", saison);
            var liste = new List<(long, int)>();
            using var l = sql.ExecuteReader();
            while (l.Read()) liste.Add((l.GetInt64(0), l.GetInt32(1)));
            return liste;
        }

        internal sealed record RecompenseSaison(long Personnage, int Saison, int Ligue, int Objet, int Quantite, int Ornement, long DonneeLe);

        internal static void EcrireRecompense(SqliteConnection connexion, RecompenseSaison r, SqliteTransaction? tx = null)
        {
            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = """
                INSERT OR IGNORE INTO ArenaSeasonRewards (CharacterId, Season, League, ItemId, Quantity, Ornament, GivenAt)
                VALUES ($p, $s, $l, $o, $q, $orn, $d);
                """;
            sql.Parameters.AddWithValue("$p", r.Personnage);
            sql.Parameters.AddWithValue("$s", r.Saison);
            sql.Parameters.AddWithValue("$l", r.Ligue);
            sql.Parameters.AddWithValue("$o", r.Objet);
            sql.Parameters.AddWithValue("$q", r.Quantite);
            sql.Parameters.AddWithValue("$orn", r.Ornement);
            sql.Parameters.AddWithValue("$d", r.DonneeLe);
            sql.ExecuteNonQuery();
        }

        /// <summary>Les récompenses pas encore remises (d'un personnage, ou de tous si 0).</summary>
        internal static List<RecompenseSaison> RecompensesEnAttente(SqliteConnection connexion, long personnage = 0)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT CharacterId, Season, League, ItemId, Quantity, Ornament, GivenAt FROM ArenaSeasonRewards " +
                              "WHERE GivenAt = 0" + (personnage != 0 ? " AND CharacterId = $p" : "") + " ORDER BY Season, CharacterId;";
            if (personnage != 0) sql.Parameters.AddWithValue("$p", personnage);
            var liste = new List<RecompenseSaison>();
            using var l = sql.ExecuteReader();
            while (l.Read())
                liste.Add(new RecompenseSaison(l.GetInt64(0), l.GetInt32(1), l.GetInt32(2), l.GetInt32(3), l.GetInt32(4),
                                               l.GetInt32(5), l.GetInt64(6)));
            return liste;
        }

        /// <summary>Marque une récompense remise ; faux si elle l'était déjà (une seule remise, même à deux fils).</summary>
        internal static bool MarquerRemise(SqliteConnection connexion, long personnage, int saison, long quand)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "UPDATE ArenaSeasonRewards SET GivenAt = $d WHERE CharacterId = $p AND Season = $s AND GivenAt = 0;";
            sql.Parameters.AddWithValue("$d", quand);
            sql.Parameters.AddWithValue("$p", personnage);
            sql.Parameters.AddWithValue("$s", saison);
            return sql.ExecuteNonQuery() > 0;
        }

        /// <summary>
        /// Les ligues où est le personnage, tous modes et toutes saisons (ligue → nombre de lignes), pour le critère
        /// <c>lB</c> des succès (étape D1b-297). Vide si la table n'existe pas (ligues jamais démarrées).
        /// </summary>
        internal static List<(int Ligue, long Lignes)> Ligues(SqliteConnection connexion, long personnage)
        {
            var res = new List<(int, long)>();
            using (var existe = connexion.CreateCommand())
            {
                existe.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'ArenaRatings';";
                if (Convert.ToInt64(existe.ExecuteScalar()) == 0) return res;
            }
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT League, COUNT(*) FROM ArenaRatings WHERE CharacterId = $id AND League > 0 GROUP BY League;";
            sql.Parameters.AddWithValue("$id", personnage);
            using var l = sql.ExecuteReader();
            while (l.Read()) res.Add((l.GetInt32(0), l.GetInt64(1)));
            return res;
        }

        /// <summary>Compteurs pour les succès (D1b-297) : victoires de toutes les saisons et meilleure ligue atteinte.</summary>
        internal static (int Victoires, int MeilleureCote) Compteurs(SqliteConnection connexion, long personnage)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT COALESCE(SUM(Wins), 0), COALESCE(MAX(Best), 0) FROM ArenaRatings WHERE CharacterId = $id;";
            sql.Parameters.AddWithValue("$id", personnage);
            using var l = sql.ExecuteReader();
            l.Read();
            return (l.GetInt32(0), l.GetInt32(1));
        }
    }
}
