using System;
using System.Collections.Generic;
using Astresang.Launcher;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// Ce qu'un compte a mis dans une de ses listes. <see cref="StatutMasque"/> (étape D1b-72) n'est pas une liste :
    /// une ligne (compte, cible 0) dit que le joueur a coché « masquer mon statut » dans la fenêtre Amis.
    /// </summary>
    /// <remarks>
    /// Étape D1b-133 : les quatre options « me prévenir » du jeu se gardent comme le statut (compte, cible 0), une
    /// ligne seulement quand le choix s'écarte du départ (<see cref="OptionsSociales"/>).
    /// </remarks>
    public enum GenreLien
    {
        Contact = 1, Ennemi = 2, StatutMasque = 3,
        SansAvisDeConnexion = 4, AvisDeNiveau = 5, AvisDeSucces = 6, AvisDeMort = 7,
    }

    /// <summary>
    /// Les listes sociales gardées en base (étape D1b-31) : une ligne par compte, par cible et par genre
    /// dans <c>ContactsSociaux</c> de <c>world.db</c>. Les listes sont par COMPTE comme dans le client
    /// (il retire un contact ou un ennemi par numéro de compte). Les ignorés ne sont pas ici : ils ne
    /// durent que la session (le client n'a aucun message pour les recharger).
    /// La table se crée d'elle-même au premier usage (ajout seul), notée « social-1 » dans <c>AstresangMigrations</c>.
    /// </summary>
    public sealed class MagasinSocial
    {
        private const string Migration = "social-1";

        private const string Tables = @"
            CREATE TABLE IF NOT EXISTS ContactsSociaux (
                Compte INTEGER NOT NULL,
                Cible INTEGER NOT NULL,
                Genre INTEGER NOT NULL,
                AjouteLe TEXT NOT NULL,
                PRIMARY KEY (Compte, Cible, Genre)
            );
            CREATE INDEX IF NOT EXISTS ContactsSociauxParCible ON ContactsSociaux (Cible, Genre);";

        private readonly string _monde;
        private readonly string _comptes;
        private readonly object _verrou = new();
        private volatile bool _pret;

        public MagasinSocial(string monde, string comptes)
        {
            _monde = monde;
            _comptes = comptes;
        }

        public static MagasinSocial Depuis() => new(Astresang.Server.DatabaseManager.WorldConnectionString, Paths.AuthConnectionString);

        private SqliteConnection Monde()
        {
            var c = new SqliteConnection(_monde);
            c.Open();
            if (!_pret) Preparer(c);
            return c;
        }

        private void Preparer(SqliteConnection c)
        {
            lock (_verrou)
            {
                if (_pret) return;
                using var t = c.BeginTransaction();
                using (var q = c.CreateCommand())
                {
                    q.Transaction = t;
                    q.CommandText = "CREATE TABLE IF NOT EXISTS AstresangMigrations (Name TEXT PRIMARY KEY, AppliedAt TEXT NOT NULL);" + Tables +
                                    "INSERT OR IGNORE INTO AstresangMigrations (Name, AppliedAt) VALUES ($n, $q);";
                    q.Parameters.AddWithValue("$n", Migration);
                    q.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
                    q.ExecuteNonQuery();
                }
                OublierStatutsDeConnexion(c, t);
                t.Commit();
                _pret = true;
            }
        }

        /// <summary>
        /// Une fois par base (« social-2 », étape D1b-100) : jusqu'ici chaque connexion avec le vrai jeu écrivait
        /// « statut masqué » (son envoi de connexion, case fausse d'origine, lu comme un clic). Ces lignes ne sont
        /// pas des choix du joueur : elles s'oublient, si le réglage d'ignorer cet envoi est actif.
        /// </summary>
        private const string MigrationStatuts = "social-2";

        private static void OublierStatutsDeConnexion(SqliteConnection c, SqliteTransaction t)
        {
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = "SELECT 1 FROM AstresangMigrations WHERE Name = $n;";
            q.Parameters.AddWithValue("$n", MigrationStatuts);
            if (q.ExecuteScalar() != null || !ReglagesStatut.IgnorerALaConnexion()) return;
            q.CommandText = "DELETE FROM ContactsSociaux WHERE Genre = $g;";
            q.Parameters.AddWithValue("$g", (int)GenreLien.StatutMasque);
            int oublies = q.ExecuteNonQuery();
            q.CommandText = "INSERT OR IGNORE INTO AstresangMigrations (Name, AppliedAt) VALUES ($n, $q);";
            q.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
            q.ExecuteNonQuery();
            if (oublies > 0)
                Console.WriteLine($"[Social] {oublies} « statut masqué » écrit(s) par l'envoi de connexion du jeu oublié(s) (social-2).");
        }

        /// <summary>Ajoute le lien. Faux s'il y était déjà.</summary>
        public bool Ajouter(long compte, long cible, GenreLien genre)
        {
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT OR IGNORE INTO ContactsSociaux (Compte, Cible, Genre, AjouteLe) VALUES ($c, $d, $g, $q);";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", cible);
            q.Parameters.AddWithValue("$g", (int)genre);
            q.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
            return q.ExecuteNonQuery() > 0;
        }

        /// <summary>Retire le lien. Faux s'il n'y était pas.</summary>
        public bool Retirer(long compte, long cible, GenreLien genre)
        {
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "DELETE FROM ContactsSociaux WHERE Compte = $c AND Cible = $d AND Genre = $g;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", cible);
            q.Parameters.AddWithValue("$g", (int)genre);
            return q.ExecuteNonQuery() > 0;
        }

        public bool Existe(long compte, long cible, GenreLien genre)
        {
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM ContactsSociaux WHERE Compte = $c AND Cible = $d AND Genre = $g;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", cible);
            q.Parameters.AddWithValue("$g", (int)genre);
            return q.ExecuteScalar() != null;
        }

        /// <summary>Les comptes que <paramref name="compte"/> a mis dans cette liste, du plus ancien au plus récent.</summary>
        public List<long> Liste(long compte, GenreLien genre)
        {
            var l = new List<long>();
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Cible FROM ContactsSociaux WHERE Compte = $c AND Genre = $g ORDER BY AjouteLe, Cible;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$g", (int)genre);
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(r.GetInt64(0));
            return l;
        }

        /// <summary>Les comptes qui ont mis <paramref name="cible"/> dans cette liste.</summary>
        public List<long> QuiMa(long cible, GenreLien genre)
        {
            var l = new List<long>();
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Compte FROM ContactsSociaux WHERE Cible = $d AND Genre = $g;";
            q.Parameters.AddWithValue("$d", cible);
            q.Parameters.AddWithValue("$g", (int)genre);
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(r.GetInt64(0));
            return l;
        }

        public int Nombre(long compte, GenreLien genre) => Liste(compte, genre).Count;

        // ─── Trouver qui le joueur vise ────────────────────────────────────────────────────

        /// <summary>Le compte d'un personnage, par son nom exact (sans tenir compte des majuscules). 0 sinon.</summary>
        public long CompteDuPersonnage(string nom)
        {
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT AccountId FROM Characters WHERE Name = $n COLLATE NOCASE LIMIT 1;";
            q.Parameters.AddWithValue("$n", nom);
            object? v = q.ExecuteScalar();
            return v == null || v is DBNull ? 0 : Convert.ToInt64(v);
        }

        /// <summary>
        /// Le compte au pseudo donné. Le tag (<see cref="TagDe"/>), s'il est là, départage ; sans tag, un seul
        /// compte doit porter ce pseudo. 0 sinon.
        /// </summary>
        public long CompteDuPseudo(string pseudo, string tag)
        {
            using var c = new SqliteConnection(_comptes);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id FROM Accounts WHERE Nickname = $n COLLATE NOCASE;";
            q.Parameters.AddWithValue("$n", pseudo);
            var ids = new List<long>();
            using (var r = q.ExecuteReader()) while (r.Read()) ids.Add(r.GetInt64(0));
            if (tag.Length > 0)
            {
                var memeTag = ids.FindAll(i => TagDe(i) == tag);
                return memeTag.Count == 1 ? memeTag[0] : 0;
            }
            return ids.Count == 1 ? ids[0] : 0;
        }

        /// <summary>
        /// Le tag montré après le pseudo (« Pseudo#0042 ») : les quatre derniers chiffres du numéro du compte.
        /// Le client refuse un tag tapé qui n'a pas exactement quatre caractères (fhl.bfcl).
        /// </summary>
        public static string TagDe(long compte) => (compte % 10000).ToString("D4");

        /// <summary>Le pseudo d'un compte (vide s'il n'existe pas).</summary>
        public string PseudoDe(long compte)
        {
            if (compte <= 0) return "";
            using var c = new SqliteConnection(_comptes);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Nickname FROM Accounts WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", compte);
            return q.ExecuteScalar() as string ?? "";
        }
    }
}
