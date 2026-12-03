using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Les ressources d'une guilde (étape D1b-17, décision S6.14) : une table générique, prête pour les
    /// futurs dons à la guilde (kamas, Osatons, ogrines, autres), sans dons ni bonus pour l'instant.
    /// Le choix des ressources acceptées se fera à la fin du projet : la table prend n'importe quel
    /// nom de ressource (lettres, chiffres, « _ », « - », « . »).
    ///
    ///   GuildeRessources        (Guilde, Ressource, Quantite)                    le solde
    ///   GuildeRessourcesJournal (Id, Guilde, Ressource, Quand, Variation, Solde, Qui, Motif)
    ///
    /// Un solde ne descend jamais sous zéro ; chaque mouvement est une transaction qui écrit le solde
    /// et sa ligne de journal ensemble. Les Osatons sont liés au compte (S6.3) : les donner à une guilde
    /// sera un choix de la fin du projet, la table ne le permet ni ne l'interdit.
    /// </summary>
    public sealed class RessourcesGuilde
    {
        public const string Kamas = "kamas";
        public const string Osatons = "osatons";
        public const string Ogrines = "ogrines";

        private readonly string _connexion;

        public RessourcesGuilde(string connexion) => _connexion = connexion;

        private static RessourcesGuilde? _actuel;

        public static RessourcesGuilde Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        public static RessourcesGuilde Creer(string connexion)
        {
            var r = new RessourcesGuilde(connexion);
            r.CreerTables();
            return r;
        }

        public Func<DateTimeOffset> Maintenant { get; set; } = () => DateTimeOffset.UtcNow;

        public sealed record Mouvement(long Id, string Ressource, DateTimeOffset Quand, long Variation, long Solde, long Qui, string Motif);

        public void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS GuildeRessources (
                    Guilde    INTEGER NOT NULL,
                    Ressource TEXT NOT NULL,
                    Quantite  INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Ressource));
                CREATE TABLE IF NOT EXISTS GuildeRessourcesJournal (
                    Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                    Guilde    INTEGER NOT NULL,
                    Ressource TEXT NOT NULL,
                    Quand     INTEGER NOT NULL,
                    Variation INTEGER NOT NULL,
                    Solde     INTEGER NOT NULL,
                    Qui       INTEGER NOT NULL DEFAULT 0,
                    Motif     TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS GuildeRessourcesJournalGuilde ON GuildeRessourcesJournal (Guilde, Id);";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        /// <summary>Un nom de ressource accepté : 1 à 32 caractères, lettres minuscules, chiffres, « _ », « - », « . ».</summary>
        public static bool NomValide(string? ressource)
        {
            if (string.IsNullOrEmpty(ressource) || ressource.Length > 32) return false;
            foreach (char ch in ressource)
                if (!(char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '_' || ch == '-' || ch == '.')) return false;
            return true;
        }

        public long Solde(long guilde, string ressource)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Quantite FROM GuildeRessources WHERE Guilde = $g AND Ressource = $r;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$r", ressource);
            return t.ExecuteScalar() is long q ? q : 0;
        }

        /// <summary>Tous les soldes non nuls de la guilde.</summary>
        public Dictionary<string, long> Soldes(long guilde)
        {
            var sortie = new Dictionary<string, long>(StringComparer.Ordinal);
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Ressource, Quantite FROM GuildeRessources WHERE Guilde = $g AND Quantite <> 0 ORDER BY Ressource;";
            t.Parameters.AddWithValue("$g", guilde);
            using var r = t.ExecuteReader();
            while (r.Read()) sortie[r.GetString(0)] = r.GetInt64(1);
            return sortie;
        }

        /// <summary>
        /// Ajoute (positif) ou retire (négatif) une quantité. Rend le nouveau solde, ou null si la
        /// ressource est mal nommée, la variation nulle, ou si le solde passerait sous zéro (rien
        /// n'est écrit alors).
        /// </summary>
        public long? Bouger(long guilde, string ressource, long variation, long qui, string motif)
        {
            if (!NomValide(ressource) || variation == 0) return null;
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            long avant;
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "SELECT Quantite FROM GuildeRessources WHERE Guilde = $g AND Ressource = $r;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$r", ressource);
                avant = t.ExecuteScalar() is long q ? q : 0;
            }
            long apres;
            try { apres = checked(avant + variation); }
            catch (OverflowException) { return null; }
            if (apres < 0) return null;
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = @"INSERT INTO GuildeRessources (Guilde, Ressource, Quantite) VALUES ($g, $r, $q)
                                  ON CONFLICT(Guilde, Ressource) DO UPDATE SET Quantite = $q;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$r", ressource);
                t.Parameters.AddWithValue("$q", apres);
                t.ExecuteNonQuery();
            }
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = @"INSERT INTO GuildeRessourcesJournal (Guilde, Ressource, Quand, Variation, Solde, Qui, Motif)
                                  VALUES ($g, $r, $w, $v, $s, $qui, $m);";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$r", ressource);
                t.Parameters.AddWithValue("$w", Maintenant().ToUnixTimeMilliseconds());
                t.Parameters.AddWithValue("$v", variation);
                t.Parameters.AddWithValue("$s", apres);
                t.Parameters.AddWithValue("$qui", qui);
                t.Parameters.AddWithValue("$m", motif ?? "");
                t.ExecuteNonQuery();
            }
            tx.Commit();
            return apres;
        }

        public List<Mouvement> Journal(long guilde, int combien = 50)
        {
            var sortie = new List<Mouvement>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Id, Ressource, Quand, Variation, Solde, Qui, Motif FROM GuildeRessourcesJournal WHERE Guilde = $g ORDER BY Id DESC LIMIT $n;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$n", combien);
            using var r = t.ExecuteReader();
            while (r.Read())
                sortie.Add(new Mouvement(r.GetInt64(0), r.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
                    r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6)));
            return sortie;
        }


    }
}
