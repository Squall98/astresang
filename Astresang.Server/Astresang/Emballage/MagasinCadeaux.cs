using System;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Emballage
{
    /// <summary>
    /// Ce que contient chaque cadeau emballé (étape D1b-306), dans <c>world.db</c> : table <c>CadeauxEmballes</c>,
    /// créée ici. Le cadeau porte le numéro de sa fiche (DiceNum de l'effet 1084) : il le garde quand il change de
    /// main (échange, banque, hôtel de vente), même si son numéro d'objet change.
    /// </summary>
    /// <remarks>
    /// Le contenu garde ses effets tels quels (jets d'un équipement, familier…). Une fiche ouverte n'est pas effacée :
    /// elle est marquée <c>Ouvert</c> (rien n'est supprimé, et un cadeau ne s'ouvre qu'une fois).
    /// </remarks>
    public static class MagasinCadeaux
    {
        public const string Table = "CadeauxEmballes";

        /// <summary>Pour les tests : une autre base que <c>world.db</c>.</summary>
        public static string? ConnexionPourTests { get; set; }

        public sealed record Contenu(long Fiche, int Modele, int Quantite, string Effets, string Emballeur, string? Pour, bool Ouvert);

        private static SqliteConnection Ouvrir()
        {
            var cx = new SqliteConnection(ConnexionPourTests ?? DatabaseManager.WorldConnectionString);
            cx.Open();
            Creer(cx);
            return cx;
        }

        public static void Creer(SqliteConnection cx)
        {
            using var c = cx.CreateCommand();
            c.CommandText = $@"CREATE TABLE IF NOT EXISTS {Table} (
                Fiche INTEGER PRIMARY KEY AUTOINCREMENT,
                Modele INTEGER NOT NULL, Quantite INTEGER NOT NULL, Effets TEXT NOT NULL DEFAULT '',
                Emballeur TEXT NOT NULL DEFAULT '', Pour TEXT, EmballePar INTEGER NOT NULL DEFAULT 0,
                Le TEXT NOT NULL, Ouvert INTEGER NOT NULL DEFAULT 0, OuvertPar INTEGER NOT NULL DEFAULT 0, OuvertLe TEXT);";
            c.ExecuteNonQuery();
        }

        /// <summary>Note un contenu, rend le numéro de sa fiche.</summary>
        public static long Noter(int modele, int quantite, string effets, string emballeur, string? pour, long perso)
        {
            using var cx = Ouvrir();
            using var c = cx.CreateCommand();
            c.CommandText = $@"INSERT INTO {Table} (Modele, Quantite, Effets, Emballeur, Pour, EmballePar, Le)
                               VALUES ($m, $q, $e, $b, $p, $c, $le); SELECT last_insert_rowid();";
            c.Parameters.AddWithValue("$m", modele);
            c.Parameters.AddWithValue("$q", quantite);
            c.Parameters.AddWithValue("$e", effets ?? "");
            c.Parameters.AddWithValue("$b", emballeur ?? "");
            c.Parameters.AddWithValue("$p", (object?)pour ?? DBNull.Value);
            c.Parameters.AddWithValue("$c", perso);
            c.Parameters.AddWithValue("$le", DateTime.UtcNow.ToString("o"));
            return (long)c.ExecuteScalar()!;
        }

        public static Contenu? Lire(long fiche)
        {
            if (fiche <= 0) return null;
            using var cx = Ouvrir();
            using var c = cx.CreateCommand();
            c.CommandText = $"SELECT Fiche, Modele, Quantite, Effets, Emballeur, Pour, Ouvert FROM {Table} WHERE Fiche = $f;";
            c.Parameters.AddWithValue("$f", fiche);
            using var r = c.ExecuteReader();
            if (!r.Read()) return null;
            return new Contenu(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3), r.GetString(4),
                               r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6) != 0);
        }

        /// <summary>Marque la fiche ouverte ; faux si elle l'était déjà (un cadeau ne donne qu'une fois).</summary>
        public static bool MarquerOuvert(long fiche, long perso)
        {
            using var cx = Ouvrir();
            using var c = cx.CreateCommand();
            c.CommandText = $"UPDATE {Table} SET Ouvert = 1, OuvertPar = $p, OuvertLe = $le WHERE Fiche = $f AND Ouvert = 0;";
            c.Parameters.AddWithValue("$f", fiche);
            c.Parameters.AddWithValue("$p", perso);
            c.Parameters.AddWithValue("$le", DateTime.UtcNow.ToString("o"));
            return c.ExecuteNonQuery() == 1;
        }

        /// <summary>Rend une fiche à nouveau ouvrable (le contenu n'a pas pu être donné).</summary>
        public static void Rouvrir(long fiche)
        {
            using var cx = Ouvrir();
            using var c = cx.CreateCommand();
            c.CommandText = $"UPDATE {Table} SET Ouvert = 0, OuvertPar = 0, OuvertLe = NULL WHERE Fiche = $f;";
            c.Parameters.AddWithValue("$f", fiche);
            c.ExecuteNonQuery();
        }
    }
}
