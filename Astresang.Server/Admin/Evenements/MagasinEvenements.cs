using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>Où en est un événement.</summary>
    public static class EtatEvenement
    {
        public const string Programme = "programme";
        public const string EnCours = "en_cours";
        public const string Fini = "fini";
        /// <summary>Arrêté par le staff pendant qu'il tournait.</summary>
        public const string Arrete = "arrete";
        /// <summary>Annulé avant d'avoir commencé.</summary>
        public const string Annule = "annule";
        /// <summary>Le serveur était éteint pendant toute sa durée : il n'a jamais commencé.</summary>
        public const string Manque = "manque";

        public static bool Termine(string etat) => etat is Fini or Arrete or Annule or Manque;
    }

    /// <summary>Les sortes d'annonces du planificateur.</summary>
    public static class GenreAnnonce
    {
        /// <summary>Écrite par le staff, à une date donnée.</summary>
        public const string Libre = "libre";
        /// <summary>Un événement vient d'être programmé : la date et le compte à rebours.</summary>
        public const string Programme = "programme";
        /// <summary>Un palier du compte à rebours (en jeu).</summary>
        public const string Rebours = "rebours";
        /// <summary>Un rappel sur Discord avant le début.</summary>
        public const string Rappel = "rappel";
        public const string Debut = "debut";
        public const string Fin = "fin";
        public const string Annule = "annule";
    }

    public static class EtatAnnonce
    {
        public const string Attente = "attente";
        public const string Partie = "partie";
        public const string Annulee = "annulee";
        /// <summary>Trop en retard (serveur éteint à l'heure) : elle ne part plus.</summary>
        public const string Manquee = "manquee";
    }

    /// <summary>Un événement, tel que gardé dans <c>auth.db</c>. Les dates sont en UTC.</summary>
    public sealed record EvenementServeur(long Id, string Modele, string Titre, string Parametres, DateTime Debut, DateTime Fin, bool Annonce,
                                          string Etat, DateTime CreeLe, string CreePar, DateTime? ArreteLe, string ArretePar)
    {
        public Dictionary<string, string> LesParametres()
        {
            try { return JsonSerializer.Deserialize<Dictionary<string, string>>(Parametres) ?? new(); }
            catch (JsonException) { return new(); }
        }
    }

    /// <summary>Une annonce du planificateur. <see cref="Evenement"/> 0 : une annonce libre.</summary>
    public sealed record AnnonceProgrammee(long Id, DateTime Quand, string Genre, string Texte, bool Jeu, bool Discord, long Evenement,
                                           string Etat, DateTime CreeLe, string CreePar, DateTime? PartieLe, int Dits,
                                           string DiscordEtat, string DiscordTexte, string TexteJeu);

    /// <summary>
    /// Les événements et les annonces programmées (étape DP-33) dans <c>auth.db</c>. Rien n'est effacé : un événement arrêté ou
    /// annulé, une annonce annulée gardent leur ligne.
    /// </summary>
    public sealed class MagasinEvenements
    {
        private readonly string _conexion;

        public MagasinEvenements(string conexion)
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
                CREATE TABLE IF NOT EXISTS Evenements (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Modele TEXT NOT NULL,
                    Titre TEXT NOT NULL,
                    Parametres TEXT NOT NULL DEFAULT '{}',
                    Debut TEXT NOT NULL,
                    Fin TEXT NOT NULL,
                    Annonce INTEGER NOT NULL DEFAULT 1,
                    Etat TEXT NOT NULL DEFAULT 'programme',
                    CreeLe TEXT NOT NULL,
                    CreePar TEXT NOT NULL DEFAULT '',
                    ArreteLe TEXT,
                    ArretePar TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS idx_evenements_etat ON Evenements (Etat, Debut);
                CREATE TABLE IF NOT EXISTS AnnoncesProgrammees (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Quand TEXT NOT NULL,
                    Genre TEXT NOT NULL DEFAULT 'libre',
                    Texte TEXT NOT NULL DEFAULT '',
                    Jeu INTEGER NOT NULL DEFAULT 1,
                    Discord INTEGER NOT NULL DEFAULT 0,
                    Evenement INTEGER NOT NULL DEFAULT 0,
                    Etat TEXT NOT NULL DEFAULT 'attente',
                    CreeLe TEXT NOT NULL,
                    CreePar TEXT NOT NULL DEFAULT '',
                    PartieLe TEXT,
                    Dits INTEGER NOT NULL DEFAULT 0,
                    DiscordEtat TEXT NOT NULL DEFAULT '',
                    DiscordTexte TEXT NOT NULL DEFAULT '',
                    TexteJeu TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS idx_annonces_attente ON AnnoncesProgrammees (Etat, Quand);";
            t.ExecuteNonQuery();
        }

        private static string Date(DateTime d) => d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        private static DateTime? DateOuRien(object v)
            => v is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
                ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;

        // ─── Événements ─────────────────────────────────────────────────────────────────────

        private const string ColonnesE = "Id, Modele, Titre, Parametres, Debut, Fin, Annonce, Etat, CreeLe, CreePar, ArreteLe, ArretePar";

        private static EvenementServeur LireE(SqliteDataReader r) => new(
            r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), DateOuRien(r.GetValue(4)) ?? DateTime.MinValue,
            DateOuRien(r.GetValue(5)) ?? DateTime.MinValue, r.GetInt64(6) != 0, r.GetString(7), DateOuRien(r.GetValue(8)) ?? DateTime.MinValue,
            r.GetString(9), DateOuRien(r.GetValue(10)), r.GetString(11));

        public long CreerEvenement(string modele, string titre, string parametres, DateTime debut, DateTime fin, bool annonce, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"INSERT INTO Evenements (Modele, Titre, Parametres, Debut, Fin, Annonce, Etat, CreeLe, CreePar)
                              VALUES ($m, $t, $p, $d, $f, $a, 'programme', $q, $qui); SELECT last_insert_rowid();";
            t.Parameters.AddWithValue("$m", modele);
            t.Parameters.AddWithValue("$t", titre);
            t.Parameters.AddWithValue("$p", parametres);
            t.Parameters.AddWithValue("$d", Date(debut));
            t.Parameters.AddWithValue("$f", Date(fin));
            t.Parameters.AddWithValue("$a", annonce ? 1 : 0);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$qui", qui);
            return (long)t.ExecuteScalar()!;
        }

        public EvenementServeur? LireEvenement(long id)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = $"SELECT {ColonnesE} FROM Evenements WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            using var r = t.ExecuteReader();
            return r.Read() ? LireE(r) : null;
        }

        /// <summary>Les événements d'un ou plusieurs états, rangés par début.</summary>
        public List<EvenementServeur> Evenements(params string[] etats)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            var noms = new List<string>();
            for (int i = 0; i < etats.Length; i++)
            {
                noms.Add("$e" + i);
                t.Parameters.AddWithValue("$e" + i, etats[i]);
            }
            string ou = etats.Length == 0 ? "1 = 1" : $"Etat IN ({string.Join(",", noms)})";
            t.CommandText = $"SELECT {ColonnesE} FROM Evenements WHERE {ou} ORDER BY Debut, Id";
            using var r = t.ExecuteReader();
            var liste = new List<EvenementServeur>();
            while (r.Read()) liste.Add(LireE(r));
            return liste;
        }

        /// <summary>Les derniers événements terminés, du plus récent au plus ancien.</summary>
        public List<EvenementServeur> Termines(int max)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = $"SELECT {ColonnesE} FROM Evenements WHERE Etat IN ('fini','arrete','annule','manque') ORDER BY Fin DESC, Id DESC LIMIT $max";
            t.Parameters.AddWithValue("$max", Math.Max(1, max));
            using var r = t.ExecuteReader();
            var liste = new List<EvenementServeur>();
            while (r.Read()) liste.Add(LireE(r));
            return liste;
        }

        public void ChangerEtat(long id, string etat, DateTime? fin = null, string? qui = null, DateTime? quand = null)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"UPDATE Evenements SET Etat = $e, Fin = COALESCE($f, Fin),
                              ArreteLe = COALESCE($q, ArreteLe), ArretePar = CASE WHEN $qui IS NULL THEN ArretePar ELSE $qui END WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$e", etat);
            t.Parameters.AddWithValue("$f", fin is { } f ? Date(f) : DBNull.Value);
            t.Parameters.AddWithValue("$q", quand is { } q ? Date(q) : DBNull.Value);
            t.Parameters.AddWithValue("$qui", (object?)qui ?? DBNull.Value);
            t.ExecuteNonQuery();
        }

        public long CompterEvenements()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT COUNT(*) FROM Evenements";
            return (long)t.ExecuteScalar()!;
        }

        // ─── Annonces ───────────────────────────────────────────────────────────────────────

        private const string ColonnesA = "Id, Quand, Genre, Texte, Jeu, Discord, Evenement, Etat, CreeLe, CreePar, PartieLe, Dits, DiscordEtat, DiscordTexte, TexteJeu";

        private static AnnonceProgrammee LireA(SqliteDataReader r) => new(
            r.GetInt64(0), DateOuRien(r.GetValue(1)) ?? DateTime.MinValue, r.GetString(2), r.GetString(3), r.GetInt64(4) != 0, r.GetInt64(5) != 0,
            r.GetInt64(6), r.GetString(7), DateOuRien(r.GetValue(8)) ?? DateTime.MinValue, r.GetString(9), DateOuRien(r.GetValue(10)),
            (int)r.GetInt64(11), r.GetString(12), r.GetString(13), r.GetString(14));

        public long CreerAnnonce(DateTime quandEnvoyer, string genre, string texte, bool jeu, bool discord, long evenement, string qui, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"INSERT INTO AnnoncesProgrammees (Quand, Genre, Texte, Jeu, Discord, Evenement, Etat, CreeLe, CreePar)
                              VALUES ($w, $g, $t, $j, $d, $e, 'attente', $q, $qui); SELECT last_insert_rowid();";
            t.Parameters.AddWithValue("$w", Date(quandEnvoyer));
            t.Parameters.AddWithValue("$g", genre);
            t.Parameters.AddWithValue("$t", texte);
            t.Parameters.AddWithValue("$j", jeu ? 1 : 0);
            t.Parameters.AddWithValue("$d", discord ? 1 : 0);
            t.Parameters.AddWithValue("$e", evenement);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$qui", qui);
            return (long)t.ExecuteScalar()!;
        }

        public AnnonceProgrammee? LireAnnonce(long id)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = $"SELECT {ColonnesA} FROM AnnoncesProgrammees WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            using var r = t.ExecuteReader();
            return r.Read() ? LireA(r) : null;
        }

        /// <summary>Les annonces en attente dont l'heure est venue, de la plus ancienne à la plus récente.</summary>
        public List<AnnonceProgrammee> Dues(DateTime maintenant)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = $"SELECT {ColonnesA} FROM AnnoncesProgrammees WHERE Etat = 'attente' AND Quand <= $m ORDER BY Quand, Id";
            t.Parameters.AddWithValue("$m", Date(maintenant));
            using var r = t.ExecuteReader();
            var liste = new List<AnnonceProgrammee>();
            while (r.Read()) liste.Add(LireA(r));
            return liste;
        }

        /// <summary>Les annonces : celles d'un événement (<paramref name="evenement"/> &gt; 0), ou les libres (0), ou toutes (-1).</summary>
        public List<AnnonceProgrammee> Annonces(long evenement, int max = 200)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            string ou = evenement < 0 ? "1 = 1" : "Evenement = $e";
            t.CommandText = $"SELECT {ColonnesA} FROM AnnoncesProgrammees WHERE {ou} ORDER BY Quand DESC, Id DESC LIMIT $max";
            t.Parameters.AddWithValue("$e", evenement);
            t.Parameters.AddWithValue("$max", Math.Max(1, max));
            using var r = t.ExecuteReader();
            var liste = new List<AnnonceProgrammee>();
            while (r.Read()) liste.Add(LireA(r));
            return liste;
        }

        public void NoterEnvoi(long id, string etat, DateTime quand, int dits, string texteJeu, string discordEtat, string discordTexte)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"UPDATE AnnoncesProgrammees SET Etat = $e, PartieLe = $q, Dits = $d, TexteJeu = $tj, DiscordEtat = $de, DiscordTexte = $dt
                              WHERE Id = $id";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$e", etat);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.Parameters.AddWithValue("$d", dits);
            t.Parameters.AddWithValue("$tj", texteJeu);
            t.Parameters.AddWithValue("$de", discordEtat);
            t.Parameters.AddWithValue("$dt", discordTexte);
            t.ExecuteNonQuery();
        }

        /// <summary>Annule (ou marque manquée) une annonce encore en attente ; faux si elle est déjà partie.</summary>
        public bool Clore(long id, string etat)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "UPDATE AnnoncesProgrammees SET Etat = $e WHERE Id = $id AND Etat = 'attente'";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$e", etat);
            return t.ExecuteNonQuery() == 1;
        }

        /// <summary>Avance une annonce en attente (la fin d'un événement arrêté part tout de suite).</summary>
        public void Avancer(long id, DateTime quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "UPDATE AnnoncesProgrammees SET Quand = $q WHERE Id = $id AND Etat = 'attente'";
            t.Parameters.AddWithValue("$id", id);
            t.Parameters.AddWithValue("$q", Date(quand));
            t.ExecuteNonQuery();
        }
    }
}
