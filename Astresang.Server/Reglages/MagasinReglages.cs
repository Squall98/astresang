using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Reglages
{
    /// <summary>Une ligne de l'historique : qui a changé quoi, quand, de quoi à quoi.</summary>
    /// <param name="Avant">La valeur d'avant ; null = la valeur de départ.</param>
    /// <param name="Apres">La valeur mise ; null = retour à la valeur de départ.</param>
    public sealed record LigneHistorique(long Id, DateTime QuandUtc, string Cle, string? Avant,
                                         string? Apres, string Qui, string Motif);

    /// <summary>
    /// Où vivent les réglages : <c>bases\reglages.db</c>, une base à part, à côté des trois autres.
    ///
    /// À part pour deux raisons : le panel web (Astresang-Web) la lira et l'écrira sans rien savoir
    /// du monde, et elle se sauvegarde et se remet (versions V1, V2…) sans toucher aux personnages.
    ///
    /// Deux tables. <c>Valeurs</c> ne garde que ce qui a été changé : un réglage absent vaut sa
    /// valeur de départ, si bien qu'une valeur de départ corrigée dans le code arrive partout où
    /// personne n'y a touché. <c>Historique</c> n'est jamais réécrite : on y ajoute, et revenir en
    /// arrière, c'est encore une ligne de plus [3.7].
    /// </summary>
    public sealed class MagasinReglages
    {
        private readonly string _chaine;

        public string Chemin { get; }

        public MagasinReglages(string chemin)
        {
            Chemin = chemin;
            string? dossier = Path.GetDirectoryName(chemin);
            if (!string.IsNullOrEmpty(dossier)) Directory.CreateDirectory(dossier);
            _chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();

            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE IF NOT EXISTS Valeurs (" +
                "  Cle TEXT PRIMARY KEY NOT NULL," +
                "  Valeur TEXT NOT NULL," +
                "  ModifieLe TEXT NOT NULL," +
                "  ModifiePar TEXT NOT NULL);" +
                "CREATE TABLE IF NOT EXISTS Historique (" +
                "  Id INTEGER PRIMARY KEY AUTOINCREMENT," +
                "  Quand TEXT NOT NULL," +
                "  Cle TEXT NOT NULL," +
                "  Avant TEXT NULL," +
                "  Apres TEXT NULL," +
                "  Qui TEXT NOT NULL," +
                "  Motif TEXT NOT NULL);" +
                "CREATE INDEX IF NOT EXISTS Historique_Cle ON Historique (Cle, Id);";
            cmd.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_chaine);
            c.Open();
            return c;
        }

        /// <summary>Les valeurs changées, par clé.</summary>
        public Dictionary<string, string> Valeurs()
        {
            var resultat = new Dictionary<string, string>(StringComparer.Ordinal);
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Cle, Valeur FROM Valeurs;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) resultat[r.GetString(0)] = r.GetString(1);
            return resultat;
        }

        /// <summary>
        /// Écrit une valeur (null = revenir à la valeur de départ) et sa ligne d'historique, ensemble
        /// ou pas du tout. Rend le numéro de la ligne.
        /// </summary>
        public long Ecrire(string cle, string? avant, string? apres, string qui, string motif, DateTime quandUtc)
        {
            string quand = quandUtc.ToString("o", CultureInfo.InvariantCulture);
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();

            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                if (apres == null)
                {
                    cmd.CommandText = "DELETE FROM Valeurs WHERE Cle = $cle;";
                    cmd.Parameters.AddWithValue("$cle", cle);
                }
                else
                {
                    cmd.CommandText =
                        "INSERT INTO Valeurs (Cle, Valeur, ModifieLe, ModifiePar) VALUES ($cle, $v, $q, $qui) " +
                        "ON CONFLICT(Cle) DO UPDATE SET Valeur = $v, ModifieLe = $q, ModifiePar = $qui;";
                    cmd.Parameters.AddWithValue("$cle", cle);
                    cmd.Parameters.AddWithValue("$v", apres);
                    cmd.Parameters.AddWithValue("$q", quand);
                    cmd.Parameters.AddWithValue("$qui", qui);
                }
                cmd.ExecuteNonQuery();
            }

            long id;
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO Historique (Quand, Cle, Avant, Apres, Qui, Motif) " +
                    "VALUES ($q, $cle, $avant, $apres, $qui, $motif); SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$q", quand);
                cmd.Parameters.AddWithValue("$cle", cle);
                cmd.Parameters.AddWithValue("$avant", (object?)avant ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$apres", (object?)apres ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$qui", qui);
                cmd.Parameters.AddWithValue("$motif", motif);
                id = (long)cmd.ExecuteScalar()!;
            }

            tx.Commit();
            return id;
        }

        /// <summary>Les dernières lignes de l'historique, la plus récente d'abord.</summary>
        public List<LigneHistorique> Historique(int combien, string? cle = null)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = cle == null
                ? "SELECT Id, Quand, Cle, Avant, Apres, Qui, Motif FROM Historique ORDER BY Id DESC LIMIT $n;"
                : "SELECT Id, Quand, Cle, Avant, Apres, Qui, Motif FROM Historique WHERE Cle = $cle ORDER BY Id DESC LIMIT $n;";
            cmd.Parameters.AddWithValue("$n", Math.Max(1, combien));
            if (cle != null) cmd.Parameters.AddWithValue("$cle", cle);
            return Lire(cmd);
        }

        /// <summary>Tout l'historique, dans l'ordre où il s'est fait.</summary>
        public List<LigneHistorique> ToutLHistorique()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, Quand, Cle, Avant, Apres, Qui, Motif FROM Historique ORDER BY Id;";
            return Lire(cmd);
        }

        public LigneHistorique? Ligne(long id)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, Quand, Cle, Avant, Apres, Qui, Motif FROM Historique WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            var lignes = Lire(cmd);
            return lignes.Count == 0 ? null : lignes[0];
        }

        private static List<LigneHistorique> Lire(SqliteCommand cmd)
        {
            var lignes = new List<LigneHistorique>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                lignes.Add(new LigneHistorique(
                    r.GetInt64(0),
                    DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetString(5),
                    r.GetString(6)));
            }
            return lignes;
        }
    }
}
