using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.Actualites
{
    /// <summary>Les deux sortes de textes : une actualité, ou des notes de mise à jour (qui portent une version).</summary>
    public static class GenreActualite
    {
        public const string Actualite = "actualite";
        public const string Notes = "notes";

        public static readonly string[] Tous = { Actualite, Notes };

        public static string Normaliser(string? genre) => genre == Notes ? Notes : Actualite;
    }

    /// <summary>Où en est un texte : écrit, publié partout, ou retiré (caché, jamais effacé).</summary>
    public static class EtatActualite
    {
        public const string Brouillon = "brouillon";
        public const string Publiee = "publiee";
        public const string Retiree = "retiree";
    }

    /// <summary>Ce qu'est devenu le résumé envoyé sur Discord.</summary>
    public static class EtatDiscord
    {
        /// <summary>Pas encore publié, ou publié sans Discord.</summary>
        public const string Aucun = "";
        public const string Envoye = "envoye";
        /// <summary>Discord est coupé ici (copie d'essai, réglage) : le texte prêt est gardé, rien n'est parti.</summary>
        public const string NonEnvoye = "non_envoye";
        public const string Echec = "echec";
        /// <summary>Le réglage <c>actualites.discord</c> ou <c>actualites.annonce_discord</c> est coupé.</summary>
        public const string Coupe = "coupe";
    }

    /// <summary>Une actualité ou des notes de mise à jour, telles que gardées dans <c>auth.db</c>.</summary>
    public sealed record Actualite(long Id, string Genre, string Titre, string Resume, string Corps, string Version, string Etat,
                                   DateTime CreeLe, string CreePar, DateTime ModifieLe, string ModifiePar, DateTime? PublieLe, string PubliePar,
                                   string Discord, string DiscordTexte, DateTime? DiscordLe)
    {
        public bool Publiee => Etat == EtatActualite.Publiee;
    }

    /// <summary>
    /// Les actualités et notes de mise à jour (étape DP-18, S7.8) dans <c>auth.db</c> : une table, une ligne par texte.
    /// Rien n'est effacé : « retirer » cache le texte du site et du launcher, la ligne reste.
    /// </summary>
    public sealed class MagasinActualites
    {
        private readonly string _conexion;

        public MagasinActualites(string conexion)
        {
            _conexion = conexion;
            Preparer();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private void Preparer()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS Actualites (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Genre TEXT NOT NULL DEFAULT 'actualite',
                    Titre TEXT NOT NULL,
                    Resume TEXT NOT NULL DEFAULT '',
                    Corps TEXT NOT NULL DEFAULT '',
                    Version TEXT NOT NULL DEFAULT '',
                    Etat TEXT NOT NULL DEFAULT 'brouillon',
                    CreeLe TEXT NOT NULL,
                    CreePar TEXT NOT NULL DEFAULT '',
                    ModifieLe TEXT NOT NULL,
                    ModifiePar TEXT NOT NULL DEFAULT '',
                    PublieLe TEXT,
                    PubliePar TEXT NOT NULL DEFAULT '',
                    Discord TEXT NOT NULL DEFAULT '',
                    DiscordTexte TEXT NOT NULL DEFAULT '',
                    DiscordLe TEXT);
                CREATE INDEX IF NOT EXISTS idx_actualites_publiees ON Actualites (Etat, PublieLe);";
            t.ExecuteNonQuery();
        }

        private static string Date(DateTime d) => d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        private static DateTime? DateOuRien(object v)
            => v is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
                ? d : null;

        private const string Colonnes = "Id, Genre, Titre, Resume, Corps, Version, Etat, CreeLe, CreePar, ModifieLe, ModifiePar, PublieLe, PubliePar, Discord, DiscordTexte, DiscordLe";

        private static Actualite Lire(SqliteDataReader r) => new(
            r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
            DateOuRien(r.GetValue(7)) ?? DateTime.MinValue, r.GetString(8), DateOuRien(r.GetValue(9)) ?? DateTime.MinValue, r.GetString(10),
            DateOuRien(r.GetValue(11)), r.GetString(12), r.GetString(13), r.GetString(14), DateOuRien(r.GetValue(15)));

        /// <summary>Un nouveau texte, en brouillon. Rend son numéro.</summary>
        public long Creer(string genre, string titre, string resume, string corps, string version, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"INSERT INTO Actualites (Genre, Titre, Resume, Corps, Version, Etat, CreeLe, CreePar, ModifieLe, ModifiePar)
                              VALUES ($g, $t, $r, $c, $v, 'brouillon', $q, $p, $q, $p); SELECT last_insert_rowid();";
            t.Parameters.AddWithValue("$g", genre);
            t.Parameters.AddWithValue("$t", titre);
            t.Parameters.AddWithValue("$r", resume);
            t.Parameters.AddWithValue("$c", corps);
            t.Parameters.AddWithValue("$v", version);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$p", qui);
            return (long)t.ExecuteScalar()!;
        }

        /// <summary>Change le texte, quel que soit son état : une actu publiée se corrige sur place.</summary>
        public bool Modifier(long id, string genre, string titre, string resume, string corps, string version, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"UPDATE Actualites SET Genre = $g, Titre = $t, Resume = $r, Corps = $c, Version = $v, ModifieLe = $q, ModifiePar = $p
                              WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$g", genre);
            t.Parameters.AddWithValue("$t", titre);
            t.Parameters.AddWithValue("$r", resume);
            t.Parameters.AddWithValue("$c", corps);
            t.Parameters.AddWithValue("$v", version);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$p", qui);
            return t.ExecuteNonQuery() == 1;
        }

        public Actualite? Lire(long id)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = $"SELECT {Colonnes} FROM Actualites WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            using var r = t.ExecuteReader();
            return r.Read() ? Lire(r) : null;
        }

        /// <summary>Les derniers textes, du plus récent au plus ancien.</summary>
        /// <param name="publieesSeulement">Ce que voient le site et le launcher : rangées par date de publication.</param>
        /// <param name="genre">Vide : les deux genres.</param>
        public List<Actualite> Derniers(int max, bool publieesSeulement, string genre = "")
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            string ou = publieesSeulement ? "WHERE Etat = 'publiee'" : "WHERE 1 = 1";
            if (genre.Length > 0) ou += " AND Genre = $g";
            string ordre = publieesSeulement ? "PublieLe DESC, Id DESC" : "Id DESC";
            t.CommandText = $"SELECT {Colonnes} FROM Actualites {ou} ORDER BY {ordre} LIMIT $max";
            t.Parameters.AddWithValue("$g", genre);
            t.Parameters.AddWithValue("$max", Math.Max(1, max));
            using var r = t.ExecuteReader();
            var liste = new List<Actualite>();
            while (r.Read()) liste.Add(Lire(r));
            return liste;
        }

        /// <summary>Publie : la date de la première publication reste (une actu remise en ligne garde sa place).</summary>
        public bool Publier(long id, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"UPDATE Actualites SET Etat = 'publiee', PublieLe = COALESCE(PublieLe, $q), PubliePar = CASE WHEN PubliePar = '' THEN $p ELSE PubliePar END,
                              ModifieLe = $q, ModifiePar = $p WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$p", qui);
            return t.ExecuteNonQuery() == 1;
        }

        public bool Retirer(long id, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "UPDATE Actualites SET Etat = 'retiree', ModifieLe = $q, ModifiePar = $p WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$p", qui);
            return t.ExecuteNonQuery() == 1;
        }

        /// <summary>Ce qui est arrivé au résumé Discord, et son texte (la preuve, même quand rien n'est parti).</summary>
        public void NoterDiscord(long id, string etat, string texte, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "UPDATE Actualites SET Discord = $e, DiscordTexte = $t, DiscordLe = $q WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$e", etat);
            t.Parameters.AddWithValue("$t", texte);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.ExecuteNonQuery();
        }

        public long Compter(bool publieesSeulement = false)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = publieesSeulement ? "SELECT COUNT(*) FROM Actualites WHERE Etat = 'publiee'" : "SELECT COUNT(*) FROM Actualites";
            return (long)t.ExecuteScalar()!;
        }
    }
}
