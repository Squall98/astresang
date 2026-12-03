using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>Les genres de ligne de la frise [S1.18]. Les transactions reprennent le nom de <c>GenreTransaction</c>.</summary>
    public static class GenresAction
    {
        public const string Echange = "Echange", Hdv = "Hdv", ModeMarchand = "ModeMarchand", Banque = "Banque", Coffre = "Coffre", VentePnj = "VentePnj";
        public const string Detruit = "Detruit", Jete = "Jete", Recycle = "Recycle", PersonnageSupprime = "PersonnageSupprime", Ogrines = "Ogrines";
    }

    /// <summary>
    /// Une ligne de la frise : qui (compte, personnage, IP, appareil), quoi (genre, objet ou kamas), vers qui. Une
    /// transaction a une ligne par objet et une pour les kamas, comme les événements de <c>GardeTransactions</c>.
    /// <paramref name="Details"/> : un JSON libre (le personnage supprimé tel qu'il était, par exemple), pour l'annulation.
    /// </summary>
    public sealed record LigneAction(long Id, DateTime Quand, string Genre, long Compte, long Personnage, string Ip, string Appareil,
                                     long VersCompte, long VersPersonnage, string VersIp, string VersAppareil,
                                     long Uid, int Gid, int Quantite, string? Effets, long Kamas, string Details,
                                     DateTime? RestaureeLe = null, string RestaureePar = "");

    /// <summary>Un doublon vu : le même n° unique d'objet à plusieurs endroits, et les comptes gelés pour lui.</summary>
    public sealed record DoublonVu(long Id, long Uid, int Gid, string Lieux, string Comptes, DateTime VuLe, DateTime? LeveLe, string LevePar);

    /// <summary>
    /// Le magasin de la frise des actions (étape DP-27), dans <c>bases\journaux.db</c> (tables <c>ActionsEnJeu</c> et
    /// <c>DoublonsVus</c>) : rien n'en est effacé ; une ligne annulée garde sa date d'annulation (DP-27b).
    /// </summary>
    public sealed class MagasinActions
    {
        private readonly string _connexion;

        public MagasinActions(string cheminOuConnexion)
        {
            _connexion = cheminOuConnexion.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase)
                ? cheminOuConnexion
                : "Data Source=" + cheminOuConnexion.Replace('\\', '/');
            CreerTables();
        }

        public string Connexion => _connexion;

        private void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS ActionsEnJeu (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Quand TEXT NOT NULL,
                    Genre TEXT NOT NULL,
                    Compte INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL DEFAULT 0,
                    Ip TEXT NOT NULL DEFAULT '',
                    Appareil TEXT NOT NULL DEFAULT '',
                    VersCompte INTEGER NOT NULL DEFAULT 0,
                    VersPersonnage INTEGER NOT NULL DEFAULT 0,
                    VersIp TEXT NOT NULL DEFAULT '',
                    VersAppareil TEXT NOT NULL DEFAULT '',
                    Uid INTEGER NOT NULL DEFAULT 0,
                    Gid INTEGER NOT NULL DEFAULT 0,
                    Quantite INTEGER NOT NULL DEFAULT 0,
                    Effets TEXT,
                    Kamas INTEGER NOT NULL DEFAULT 0,
                    Details TEXT NOT NULL DEFAULT '{}',
                    RestaureeLe TEXT,
                    RestaureePar TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS ActionsEnJeuCompte ON ActionsEnJeu (Compte, Quand);
                CREATE INDEX IF NOT EXISTS ActionsEnJeuVers ON ActionsEnJeu (VersCompte, Quand);
                CREATE INDEX IF NOT EXISTS ActionsEnJeuUid ON ActionsEnJeu (Uid);
                CREATE TABLE IF NOT EXISTS DoublonsVus (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Uid INTEGER NOT NULL,
                    Gid INTEGER NOT NULL DEFAULT 0,
                    Lieux TEXT NOT NULL DEFAULT '',
                    Comptes TEXT NOT NULL DEFAULT '',
                    VuLe TEXT NOT NULL,
                    LeveLe TEXT,
                    LevePar TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS DoublonsVusUid ON DoublonsVus (Uid);
                CREATE TABLE IF NOT EXISTS Manquants (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Ligne INTEGER NOT NULL,
                    Genre TEXT NOT NULL,
                    Gid INTEGER NOT NULL DEFAULT 0,
                    Quantite INTEGER NOT NULL DEFAULT 0,
                    Kamas INTEGER NOT NULL DEFAULT 0,
                    Quand TEXT NOT NULL,
                    Par TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS ManquantsCompte ON Manquants (Compte);";
            t.ExecuteNonQuery();
        }

        /// <summary>Ajoute une ligne ; rend son numéro.</summary>
        public long Ajouter(LigneAction l)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO ActionsEnJeu (Quand, Genre, Compte, Personnage, Ip, Appareil, VersCompte, VersPersonnage, VersIp, VersAppareil,
                                                        Uid, Gid, Quantite, Effets, Kamas, Details)
                              VALUES ($q, $g, $c, $p, $ip, $ap, $vc, $vp, $vip, $vap, $u, $gid, $n, $e, $k, $d); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$q", Date(l.Quand));
            q.Parameters.AddWithValue("$g", l.Genre);
            q.Parameters.AddWithValue("$c", l.Compte);
            q.Parameters.AddWithValue("$p", l.Personnage);
            q.Parameters.AddWithValue("$ip", l.Ip ?? "");
            q.Parameters.AddWithValue("$ap", l.Appareil ?? "");
            q.Parameters.AddWithValue("$vc", l.VersCompte);
            q.Parameters.AddWithValue("$vp", l.VersPersonnage);
            q.Parameters.AddWithValue("$vip", l.VersIp ?? "");
            q.Parameters.AddWithValue("$vap", l.VersAppareil ?? "");
            q.Parameters.AddWithValue("$u", l.Uid);
            q.Parameters.AddWithValue("$gid", l.Gid);
            q.Parameters.AddWithValue("$n", l.Quantite);
            q.Parameters.AddWithValue("$e", (object?)l.Effets ?? DBNull.Value);
            q.Parameters.AddWithValue("$k", l.Kamas);
            q.Parameters.AddWithValue("$d", string.IsNullOrEmpty(l.Details) ? "{}" : l.Details);
            return (long)q.ExecuteScalar()!;
        }

        /// <summary>
        /// La frise d'un compte : ses lignes, et celles où il reçoit, de la plus récente à la plus ancienne, entre deux
        /// dates (null : sans borne) [S1.18, filtre par période].
        /// </summary>
        public List<LigneAction> Frise(long compte, DateTime? depuis = null, DateTime? jusqua = null, int combien = 500)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT * FROM ActionsEnJeu
                              WHERE (Compte = $c OR VersCompte = $c)
                                AND ($d IS NULL OR Quand >= $d) AND ($j IS NULL OR Quand <= $j)
                              ORDER BY Quand DESC, Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", depuis.HasValue ? Date(depuis.Value) : DBNull.Value);
            q.Parameters.AddWithValue("$j", jusqua.HasValue ? Date(jusqua.Value) : DBNull.Value);
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 5000));
            return LireLignes(q);
        }

        public LigneAction? Ligne(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT * FROM ActionsEnJeu WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            var l = LireLignes(q);
            return l.Count > 0 ? l[0] : null;
        }

        public long Compter()
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM ActionsEnJeu;";
            return (long)q.ExecuteScalar()!;
        }

        /// <summary>Le doublon de ce n° unique encore gelé (pas levé), s'il y en a un.</summary>
        public DoublonVu? DoublonEnCours(long uid)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT * FROM DoublonsVus WHERE Uid = $u AND LeveLe IS NULL ORDER BY Id DESC LIMIT 1;";
            q.Parameters.AddWithValue("$u", uid);
            var l = LireDoublons(q);
            return l.Count > 0 ? l[0] : null;
        }

        /// <summary>Le dernier doublon levé de ce n° unique (le staff l'a déjà vu et débloqué), s'il y en a un.</summary>
        public DoublonVu? DernierLeve(long uid)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT * FROM DoublonsVus WHERE Uid = $u AND LeveLe IS NOT NULL ORDER BY Id DESC LIMIT 1;";
            q.Parameters.AddWithValue("$u", uid);
            var l = LireDoublons(q);
            return l.Count > 0 ? l[0] : null;
        }

        public long NoterDoublon(long uid, int gid, string lieux, string comptes, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO DoublonsVus (Uid, Gid, Lieux, Comptes, VuLe) VALUES ($u, $g, $l, $c, $v); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$u", uid);
            q.Parameters.AddWithValue("$g", gid);
            q.Parameters.AddWithValue("$l", lieux);
            q.Parameters.AddWithValue("$c", comptes);
            q.Parameters.AddWithValue("$v", Date(quand));
            return (long)q.ExecuteScalar()!;
        }

        /// <summary>Les doublons, les gelés d'abord.</summary>
        public List<DoublonVu> Doublons(bool seulementGeles, int combien = 200)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT * FROM DoublonsVus" + (seulementGeles ? " WHERE LeveLe IS NULL" : "") +
                            " ORDER BY (LeveLe IS NULL) DESC, Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 5000));
            return LireDoublons(q);
        }

        public DoublonVu? Doublon(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT * FROM DoublonsVus WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            var l = LireDoublons(q);
            return l.Count > 0 ? l[0] : null;
        }

        /// <summary>Marque le doublon levé ; faux s'il l'était déjà.</summary>
        public bool LeverDoublon(long id, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE DoublonsVus SET LeveLe = $q, LevePar = $p WHERE Id = $i AND LeveLe IS NULL;";
            q.Parameters.AddWithValue("$q", Date(quand));
            q.Parameters.AddWithValue("$p", qui ?? "");
            q.Parameters.AddWithValue("$i", id);
            return q.ExecuteNonQuery() > 0;
        }

        /// <summary>Marque la ligne « restaurée » ; faux si elle l'était déjà (jamais deux fois) [S2.7].</summary>
        public bool MarquerRestauree(long id, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE ActionsEnJeu SET RestaureeLe = $q, RestaureePar = $p WHERE Id = $i AND RestaureeLe IS NULL;";
            q.Parameters.AddWithValue("$q", Date(quand));
            q.Parameters.AddWithValue("$p", qui ?? "");
            q.Parameters.AddWithValue("$i", id);
            return q.ExecuteNonQuery() > 0;
        }

        /// <summary>Ce qui manque chez un voleur (kamas déjà dépensés, objet recréé chez la victime) : noté sur sa fiche [S2.7].</summary>
        public void NoterManquant(long compte, long ligne, string genre, int gid, int quantite, long kamas, string par, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO Manquants (Compte, Ligne, Genre, Gid, Quantite, Kamas, Quand, Par) VALUES ($c, $l, $g, $gid, $n, $k, $q, $p);";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$l", ligne);
            q.Parameters.AddWithValue("$g", genre);
            q.Parameters.AddWithValue("$gid", gid);
            q.Parameters.AddWithValue("$n", quantite);
            q.Parameters.AddWithValue("$k", kamas);
            q.Parameters.AddWithValue("$q", Date(quand));
            q.Parameters.AddWithValue("$p", par ?? "");
            q.ExecuteNonQuery();
        }

        public sealed record Manquant(long Id, long Compte, long Ligne, string Genre, int Gid, int Quantite, long Kamas, DateTime Quand, string Par);

        /// <summary>Les manquants d'un compte (fiche du voleur).</summary>
        public List<Manquant> Manquants(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, Compte, Ligne, Genre, Gid, Quantite, Kamas, Quand, Par FROM Manquants WHERE Compte = $c ORDER BY Id DESC;";
            q.Parameters.AddWithValue("$c", compte);
            var l = new List<Manquant>();
            using var r = q.ExecuteReader();
            while (r.Read())
                l.Add(new Manquant(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt64(6), LireDate(r.GetString(7)), r.GetString(8)));
            return l;
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "PRAGMA busy_timeout = 3000;";
            t.ExecuteNonQuery();
            return c;
        }

        private static List<LigneAction> LireLignes(SqliteCommand q)
        {
            var lignes = new List<LigneAction>();
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                string S(string n) => l.IsDBNull(l.GetOrdinal(n)) ? "" : l.GetString(l.GetOrdinal(n));
                long L(string n) => l.IsDBNull(l.GetOrdinal(n)) ? 0 : l.GetInt64(l.GetOrdinal(n));
                string? restauree = l.IsDBNull(l.GetOrdinal("RestaureeLe")) ? null : l.GetString(l.GetOrdinal("RestaureeLe"));
                lignes.Add(new LigneAction(L("Id"), LireDate(S("Quand")), S("Genre"), L("Compte"), L("Personnage"), S("Ip"), S("Appareil"),
                    L("VersCompte"), L("VersPersonnage"), S("VersIp"), S("VersAppareil"), L("Uid"), (int)L("Gid"), (int)L("Quantite"),
                    l.IsDBNull(l.GetOrdinal("Effets")) ? null : l.GetString(l.GetOrdinal("Effets")), L("Kamas"), S("Details"),
                    restauree == null ? null : LireDate(restauree), S("RestaureePar")));
            }
            return lignes;
        }

        private static List<DoublonVu> LireDoublons(SqliteCommand q)
        {
            var lignes = new List<DoublonVu>();
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                lignes.Add(new DoublonVu(l.GetInt64(0), l.GetInt64(1), l.GetInt32(2), l.GetString(3), l.GetString(4), LireDate(l.GetString(5)),
                    l.IsDBNull(6) ? null : LireDate(l.GetString(6)), l.GetString(7)));
            }
            return lignes;
        }

        internal static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        internal static DateTime LireDate(string s)
            => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    }
}
