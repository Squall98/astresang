using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ComptesDeJeu
{
    /// <summary>Une ligne de la liste des comptes du panel.</summary>
    public sealed record CompteListe(long Id, string Login, string Pseudo, int Role, string? Email, string Etat, bool Test,
                                     bool Multicompte, bool Vpn, string? CreeLe, string? DerniereConnexion, bool SuppressionDemandee);

    /// <summary>Une note du staff sur un compte (cahier 5.5). Lue par le staff seulement.</summary>
    public sealed record NoteCompte(long Id, long Compte, DateTime Quand, long Auteur, string NomAuteur, string Texte);

    /// <summary>Une demande de suppression : en attente pendant le délai, puis faite ou annulée [S7.16].</summary>
    public sealed record SuppressionCompte(long Id, long Compte, DateTime DemandeeLe, DateTime Prevue, string Par, string Motif,
                                           string Etat, DateTime? FinLe, string FinPar);

    public static class EtatSuppression
    {
        public const string EnAttente = "en_attente";
        public const string Annulee = "annulee";
        public const string Faite = "faite";
    }

    /// <summary>Les filtres de la liste des comptes.</summary>
    public static class FiltreComptes
    {
        public const string Tous = "";
        public const string Test = "test";
        public const string Staff = "staff";
        public const string Multicompte = "multicompte";
        public const string Verrouilles = "verrouilles";
        public const string Suppression = "suppression";
    }

    /// <summary>
    /// Ce que la fiche du compte ajoute à <c>auth.db</c> : les notes du staff et les demandes de
    /// suppression. Et la liste des comptes, lue directement dans <c>Accounts</c> (en lecture : seul
    /// l'effacement d'un compte, au bout de son délai, y écrit).
    /// </summary>
    public sealed class MagasinFiches
    {
        private static readonly ConcurrentDictionary<string, bool> Prets = new();

        private readonly string _conexion;

        public MagasinFiches(string conexion)
        {
            _conexion = conexion;
            Preparer();
        }

        public string Conexion => _conexion;

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private static string D(DateTime d) => Restrictions.Date(d);
        private static DateTime L(string s) => Restrictions.LireDate(s);

        /// <summary>Les deux tables, une fois par base. <c>IF NOT EXISTS</c> : rejouer ne change rien.</summary>
        private void Preparer()
        {
            if (Prets.ContainsKey(_conexion)) return;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"
                CREATE TABLE IF NOT EXISTS NotesComptes (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Quand TEXT NOT NULL,
                    Auteur INTEGER NOT NULL,
                    NomAuteur TEXT NOT NULL,
                    Texte TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS NotesParCompte ON NotesComptes (Compte, Id);
                CREATE TABLE IF NOT EXISTS SuppressionsComptes (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    DemandeeLe TEXT NOT NULL,
                    Prevue TEXT NOT NULL,
                    Par TEXT NOT NULL,
                    Motif TEXT NOT NULL,
                    Etat TEXT NOT NULL,
                    FinLe TEXT,
                    FinPar TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS SuppressionsParEtat ON SuppressionsComptes (Etat, Prevue);
                CREATE INDEX IF NOT EXISTS SuppressionsParCompte ON SuppressionsComptes (Compte, Id);";
            q.ExecuteNonQuery();
            Prets[_conexion] = true;
        }

        // ─── La liste ───────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Les comptes, du plus récent au plus ancien. <paramref name="recherche"/> cherche dans le numéro,
        /// le nom de compte, le pseudo et l'adresse ; <paramref name="aussi"/> ajoute des comptes trouvés
        /// ailleurs (par le nom d'un personnage).
        /// </summary>
        public List<CompteListe> Liste(string recherche, string filtre, int combien, long avant, IReadOnlyCollection<long>? aussi = null)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            var conditions = new List<string>();
            recherche = (recherche ?? "").Trim();
            if (recherche.Length > 0)
            {
                string like = "%" + recherche.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                var ou = new List<string>
                {
                    "LOWER(a.Login) LIKE $like ESCAPE '\\'",
                    "LOWER(a.Nickname) LIKE $like ESCAPE '\\'",
                    "LOWER(COALESCE(a.Email, '')) LIKE $like ESCAPE '\\'",
                };
                q.Parameters.AddWithValue("$like", like);
                if (long.TryParse(recherche, out long id))
                {
                    ou.Add("a.Id = $id");
                    q.Parameters.AddWithValue("$id", id);
                }
                if (aussi is { Count: > 0 })
                    ou.Add($"a.Id IN ({string.Join(",", aussi.Take(500).Select(x => x.ToString()))})");
                conditions.Add("(" + string.Join(" OR ", ou) + ")");
            }
            switch (filtre)
            {
                case FiltreComptes.Test: conditions.Add("a.CompteTest = 1"); break;
                // RoleStaff n'existe que depuis DP-10 : une base plus ancienne l'a quand le module des droits a démarré.
                case FiltreComptes.Staff:
                    conditions.Add(AColonne(c, "Accounts", "RoleStaff") ? "(a.Role >= 2 OR COALESCE(a.RoleStaff, 0) > 0)" : "a.Role >= 2");
                    break;
                case FiltreComptes.Multicompte: conditions.Add("a.MulticompteAutorise = 1"); break;
                case FiltreComptes.Verrouilles: conditions.Add("a.Etat = 'verrouille'"); break;
                case FiltreComptes.Suppression: conditions.Add("s.Compte IS NOT NULL"); break;
            }
            if (avant > 0)
            {
                conditions.Add("a.Id < $avant");
                q.Parameters.AddWithValue("$avant", avant);
            }

            string ou2 = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : "";
            q.CommandText = $@"
                SELECT a.Id, a.Login, a.Nickname, a.Role, a.Email, a.Etat, a.CompteTest, a.MulticompteAutorise, a.VpnAutorise,
                       a.CreeLe, a.DerniereConnexion, s.Compte IS NOT NULL
                FROM Accounts a
                LEFT JOIN (SELECT DISTINCT Compte FROM SuppressionsComptes WHERE Etat = '{EtatSuppression.EnAttente}') s ON s.Compte = a.Id
                {ou2}
                ORDER BY a.Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 500));
            var liste = new List<CompteListe>();
            using var r = q.ExecuteReader();
            while (r.Read())
                liste.Add(new CompteListe(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? "actif" : r.GetString(5), !r.IsDBNull(6) && r.GetInt64(6) != 0, !r.IsDBNull(7) && r.GetInt64(7) != 0,
                    !r.IsDBNull(8) && r.GetInt64(8) != 0, r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
                    r.GetInt64(11) != 0));
            return liste;
        }

        /// <summary>Les comptes qui existent parmi ceux-là : une sélection en masse ne vise pas un compte inconnu.</summary>
        public HashSet<long> Existants(IEnumerable<long> comptes)
        {
            var ids = comptes.Where(x => x > 0).Distinct().Take(500).ToList();
            var existants = new HashSet<long>();
            if (ids.Count == 0) return existants;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT Id FROM Accounts WHERE Id IN ({string.Join(",", ids)});";
            using var r = q.ExecuteReader();
            while (r.Read()) existants.Add(r.GetInt64(0));
            return existants;
        }

        private static bool AColonne(SqliteConnection c, string table, string colonne)
        {
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT 1 FROM pragma_table_info('{table}') WHERE name = $c;";
            q.Parameters.AddWithValue("$c", colonne);
            return q.ExecuteScalar() != null;
        }

        // ─── Les notes ──────────────────────────────────────────────────────────────────────

        public NoteCompte AjouterNote(long compte, DateTime quand, long auteur, string nomAuteur, string texte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO NotesComptes (Compte, Quand, Auteur, NomAuteur, Texte) VALUES ($c, $q, $a, $n, $t); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$a", auteur);
            q.Parameters.AddWithValue("$n", nomAuteur);
            q.Parameters.AddWithValue("$t", texte);
            return new NoteCompte((long)q.ExecuteScalar()!, compte, quand, auteur, nomAuteur, texte);
        }

        public List<NoteCompte> Notes(long compte, int combien = 100)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, Compte, Quand, Auteur, NomAuteur, Texte FROM NotesComptes WHERE Compte = $c ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 1000));
            var notes = new List<NoteCompte>();
            using var r = q.ExecuteReader();
            while (r.Read()) notes.Add(new NoteCompte(r.GetInt64(0), r.GetInt64(1), L(r.GetString(2)), r.GetInt64(3), r.GetString(4), r.GetString(5)));
            return notes;
        }

        // ─── La suppression ─────────────────────────────────────────────────────────────────

        private static SuppressionCompte LireSuppression(SqliteDataReader r) => new(
            r.GetInt64(0), r.GetInt64(1), L(r.GetString(2)), L(r.GetString(3)), r.GetString(4), r.GetString(5), r.GetString(6),
            r.IsDBNull(7) ? null : L(r.GetString(7)), r.GetString(8));

        private const string ChampsSuppression = "Id, Compte, DemandeeLe, Prevue, Par, Motif, Etat, FinLe, FinPar";

        /// <summary>La dernière demande du compte, quel que soit son état.</summary>
        public SuppressionCompte? Suppression(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {ChampsSuppression} FROM SuppressionsComptes WHERE Compte = $c ORDER BY Id DESC LIMIT 1;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            return r.Read() ? LireSuppression(r) : null;
        }

        public SuppressionCompte DemanderSuppression(long compte, DateTime quand, DateTime prevue, string par, string motif)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $@"INSERT INTO SuppressionsComptes (Compte, DemandeeLe, Prevue, Par, Motif, Etat) VALUES ($c, $q, $p, $par, $m, '{EtatSuppression.EnAttente}');
                               SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$p", D(prevue));
            q.Parameters.AddWithValue("$par", par);
            q.Parameters.AddWithValue("$m", motif);
            long id = (long)q.ExecuteScalar()!;
            return new SuppressionCompte(id, compte, quand, prevue, par, motif, EtatSuppression.EnAttente, null, "");
        }

        /// <summary>Termine la demande en attente : annulée, ou faite. Faux s'il n'y en avait pas.</summary>
        public bool Terminer(long compte, string etat, DateTime quand, string par)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"UPDATE SuppressionsComptes SET Etat = $e, FinLe = $q, FinPar = $p WHERE Compte = $c AND Etat = '{EtatSuppression.EnAttente}';";
            q.Parameters.AddWithValue("$e", etat);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$p", par);
            q.Parameters.AddWithValue("$c", compte);
            return q.ExecuteNonQuery() > 0;
        }

        /// <summary>Les demandes dont le délai est passé.</summary>
        public List<SuppressionCompte> Echues(DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {ChampsSuppression} FROM SuppressionsComptes WHERE Etat = '{EtatSuppression.EnAttente}' AND Prevue <= $m ORDER BY Id;";
            q.Parameters.AddWithValue("$m", D(maintenant));
            var liste = new List<SuppressionCompte>();
            using var r = q.ExecuteReader();
            while (r.Read()) liste.Add(LireSuppression(r));
            return liste;
        }

        // ─── L'effacement ───────────────────────────────────────────────────────────────────

        /// <summary>
        /// Efface un compte au bout de son délai. La ligne du compte reste (son numéro tient les
        /// restrictions et le journal), vidée de ce qui dit qui il est.
        /// Un compte banni <b>garde ce qui maintient le bannissement</b> [S7.16] : l'adresse
        /// canonique (la même adresse ne refait pas de compte, RF.12), les empreintes de ses appareils,
        /// ses connexions (IP), ses restrictions, son historique et les notes du staff.
        /// Les autres perdent tout cela.
        /// </summary>
        private static bool TableExiste(SqliteConnection c, SqliteTransaction? t, string table)
        {
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n;";
            q.Parameters.AddWithValue("$n", table);
            return Convert.ToInt64(q.ExecuteScalar()) > 0;
        }

        private static bool ColonneRoleStaff(SqliteConnection c, SqliteTransaction? t)
        {
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Accounts') WHERE name = 'RoleStaff';";
            return Convert.ToInt64(q.ExecuteScalar()) > 0;
        }

        /// <summary>
        /// Au démarrage : les comptes déjà supprimés avant D1b-224 gardaient leur rôle (P3) et restaient « Administrateur »
        /// dans l'équipe. On le leur retire, une fois pour toutes (rejouer ne change rien). Rend le nombre de comptes remis.
        /// </summary>
        public int RetirerRolesDesSupprimes()
        {
            Preparer();
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            int remis;
            if (!ColonneRoleStaff(c, t)) return 0;
            using (var q = c.CreateCommand())
            {
                q.Transaction = t;
                q.CommandText = $@"UPDATE Accounts SET Role = {Roles.Jugador}, RoleStaff = NULL
                    WHERE (Role > {Roles.Jugador} OR RoleStaff IS NOT NULL)
                      AND Id IN (SELECT Compte FROM SuppressionsComptes WHERE Etat = '{EtatSuppression.Faite}');";
                remis = q.ExecuteNonQuery();
            }
            if (TableExiste(c, t, "DroitsParCompte"))
            {
                using var e = c.CreateCommand();
                e.Transaction = t;
                e.CommandText = $"DELETE FROM DroitsParCompte WHERE Compte IN (SELECT Compte FROM SuppressionsComptes WHERE Etat = '{EtatSuppression.Faite}');";
                e.ExecuteNonQuery();
            }
            t.Commit();
            return remis;
        }

        public void Effacer(long compte, bool banni, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            void Faire(string sql)
            {
                using var q = c.CreateCommand();
                q.Transaction = t;
                q.CommandText = sql;
                q.Parameters.AddWithValue("$c", compte);
                q.Parameters.AddWithValue("$q", D(quand));
                q.ExecuteNonQuery();
            }

            Faire(@"UPDATE Accounts SET Login = 'supprime-' || Id, Nickname = 'Compte supprimé ' || Id, PseudoCanon = NULL,
                        Password = '', Email = NULL, EmailEnAttente = NULL, EmailVerifieLe = NULL,
                        TotpChiffre = NULL, TotpEnAttente = NULL, RecupEmpreinte = NULL, GameToken = NULL, LauncherToken = NULL,
                        Etat = 'verrouille', EtatMotif = 'Compte supprimé.', EtatDepuis = $q
                    WHERE Id = $c;");
            // P3 (D1b-224) : un compte supprimé n'est plus du staff, ni par son rôle staff, ni par l'ancien rôle de jeu.
            Faire(ColonneRoleStaff(c, t)
                ? $"UPDATE Accounts SET Role = {Roles.Jugador}, RoleStaff = NULL WHERE Id = $c;"
                : $"UPDATE Accounts SET Role = {Roles.Jugador} WHERE Id = $c;");
            if (TableExiste(c, t, "DroitsParCompte")) Faire("DELETE FROM DroitsParCompte WHERE Compte = $c;");
            Faire("DELETE FROM Sessions WHERE Compte = $c;");
            Faire("DELETE FROM JetonsCompte WHERE Compte = $c;");
            Faire("DELETE FROM DefisConnexion WHERE Compte = $c;");
            Faire("DELETE FROM EmailsEnvoyes WHERE Compte = $c;");
            if (!banni)
            {
                Faire("UPDATE Accounts SET EmailCanonique = NULL, EmailRessemblance = NULL, Foyer = NULL WHERE Id = $c;");
                Faire("DELETE FROM AppareilsConfiance WHERE Compte = $c;");
                Faire("DELETE FROM HistoriqueConnexions WHERE Compte = $c;");
                Faire("DELETE FROM HistoriqueCompte WHERE Compte = $c;");
                Faire("DELETE FROM Restrictions WHERE Compte = $c;");
                Faire("DELETE FROM NotesComptes WHERE Compte = $c;");
            }
            t.Commit();
        }
    }
}
