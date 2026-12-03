using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Ce que les missions de guilde gardent dans world.db (étape D1b-280). Quatre tables à elles, créées ici
    /// (pas dans <c>DatabaseManager</c>) :
    /// <list type="bullet">
    /// <item><c>GuildeMissionsChoix</c> : par guilde, les rangs et catégories cochés, le palier en cours et celui
    /// choisi pour la semaine suivante, et si la guilde a déjà fait son premier choix.</item>
    /// <item><c>GuildeMissionsSemaine</c> : par guilde et semaine (clé = date du mardi), le palier de la semaine,
    /// les points d'activité de la jauge et le nombre de relances.</item>
    /// <item><c>GuildeMissionsReserve</c> : les missions tirées, une par place (1 à 12), et si elle a été faite.</item>
    /// <item><c>GuildeMissionsRelancees</c> : les missions relancées, qui ne reviennent ni cette semaine ni la suivante.</item>
    /// </list>
    /// </summary>
    internal static class MagasinMissionsGuilde
    {
        internal static readonly object Verrou = new();

        internal static SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(GuildStore.ConnectionStringOverride ?? DatabaseManager.WorldConnectionString);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS GuildeMissionsChoix (
                    Guilde INTEGER PRIMARY KEY,
                    Rangs TEXT NOT NULL,
                    Categories TEXT NOT NULL,
                    Palier INTEGER NOT NULL,
                    PalierSuivant INTEGER,
                    Choisi INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsSemaine (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Palier INTEGER NOT NULL,
                    Points INTEGER NOT NULL DEFAULT 0,
                    Relances INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Semaine)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsReserve (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Place INTEGER NOT NULL,
                    Mission INTEGER NOT NULL,
                    Faite INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Semaine, Place)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsRelancees (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Mission INTEGER NOT NULL,
                    PRIMARY KEY (Guilde, Semaine, Mission)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsProgres (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Objectif INTEGER NOT NULL,
                    Compte INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Semaine, Objectif)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsJalons (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Jalon INTEGER NOT NULL,
                    Points INTEGER NOT NULL,
                    Xp INTEGER NOT NULL,
                    Reconnaissance INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL,
                    Quand TEXT NOT NULL,
                    PRIMARY KEY (Guilde, Semaine, Jalon)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsEvenements (
                    Evenement INTEGER PRIMARY KEY,
                    Ouvert INTEGER NOT NULL,
                    Quand TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsSpeciales (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Mission INTEGER NOT NULL,
                    Faite INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Semaine, Mission)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsParticipants (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Mission INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL,
                    Paye INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Semaine, Mission, Personnage)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsInscrits (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Mission INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL,
                    PRIMARY KEY (Guilde, Semaine, Mission, Personnage)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsMembres (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Personnage INTEGER NOT NULL,
                    Jetons INTEGER NOT NULL DEFAULT 0,
                    Remis INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Semaine, Personnage)
                );
                CREATE TABLE IF NOT EXISTS GuildeMissionsVersements (
                    Guilde INTEGER NOT NULL,
                    Semaine TEXT NOT NULL,
                    Reconnaissances INTEGER NOT NULL,
                    Onglet INTEGER NOT NULL,
                    Quand TEXT NOT NULL,
                    PRIMARY KEY (Guilde, Semaine)
                );";
            cmd.ExecuteNonQuery();
            return c;
        }

        internal sealed record Choix(long Guilde, IReadOnlyList<int> Rangs, IReadOnlyList<int> Categories, int Palier,
                                     int? PalierSuivant, bool Choisi);

        internal sealed record Place(int Numero, int Mission, bool Faite);

        internal sealed record Semaine(long Guilde, string Cle, int Palier, long Points, int Relances, IReadOnlyList<Place> Reserve);

        internal static Choix? LireChoix(SqliteConnection c, long guilde, SqliteTransaction? t = null)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = "SELECT Rangs, Categories, Palier, PalierSuivant, Choisi FROM GuildeMissionsChoix WHERE Guilde = $g;";
            cmd.Parameters.AddWithValue("$g", guilde);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new Choix(guilde, ReglesMissionsGuilde.Liste(r.GetString(0)), ReglesMissionsGuilde.Liste(r.GetString(1)),
                             r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetInt64(4) != 0);
        }

        internal static void EcrireChoix(SqliteConnection c, Choix ch, SqliteTransaction? t = null)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"INSERT INTO GuildeMissionsChoix (Guilde, Rangs, Categories, Palier, PalierSuivant, Choisi)
                                VALUES ($g, $r, $c, $p, $s, $ch)
                                ON CONFLICT(Guilde) DO UPDATE SET Rangs = $r, Categories = $c, Palier = $p,
                                    PalierSuivant = $s, Choisi = $ch;";
            cmd.Parameters.AddWithValue("$g", ch.Guilde);
            cmd.Parameters.AddWithValue("$r", ReglesMissionsGuilde.Texte(ch.Rangs));
            cmd.Parameters.AddWithValue("$c", ReglesMissionsGuilde.Texte(ch.Categories));
            cmd.Parameters.AddWithValue("$p", ch.Palier);
            cmd.Parameters.AddWithValue("$s", (object?)ch.PalierSuivant ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ch", ch.Choisi ? 1 : 0);
            cmd.ExecuteNonQuery();
        }

        internal static Semaine? LireSemaine(SqliteConnection c, long guilde, string cle, SqliteTransaction? t = null)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = "SELECT Palier, Points, Relances FROM GuildeMissionsSemaine WHERE Guilde = $g AND Semaine = $s;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            int palier, relances;
            long points;
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read()) return null;
                palier = r.GetInt32(0);
                points = r.GetInt64(1);
                relances = r.GetInt32(2);
            }
            var lire = c.CreateCommand();
            lire.Transaction = t;
            lire.CommandText = "SELECT Place, Mission, Faite FROM GuildeMissionsReserve WHERE Guilde = $g AND Semaine = $s ORDER BY Place;";
            lire.Parameters.AddWithValue("$g", guilde);
            lire.Parameters.AddWithValue("$s", cle);
            var places = new List<Place>();
            using (var r = lire.ExecuteReader())
                while (r.Read()) places.Add(new Place(r.GetInt32(0), r.GetInt32(1), r.GetInt64(2) != 0));
            return new Semaine(guilde, cle, palier, points, relances, places);
        }

        /// <summary>Écrit une semaine neuve (ou la remplace entière, réserve comprise).</summary>
        internal static void EcrireSemaine(SqliteConnection c, long guilde, string cle, int palier, IReadOnlyList<int> missions,
                                           SqliteTransaction t)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"INSERT INTO GuildeMissionsSemaine (Guilde, Semaine, Palier) VALUES ($g, $s, $p)
                                ON CONFLICT(Guilde, Semaine) DO UPDATE SET Palier = $p;
                                DELETE FROM GuildeMissionsReserve WHERE Guilde = $g AND Semaine = $s;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$p", palier);
            cmd.ExecuteNonQuery();
            for (int i = 0; i < missions.Count; i++)
            {
                var ins = c.CreateCommand();
                ins.Transaction = t;
                ins.CommandText = "INSERT INTO GuildeMissionsReserve (Guilde, Semaine, Place, Mission) VALUES ($g, $s, $n, $m);";
                ins.Parameters.AddWithValue("$g", guilde);
                ins.Parameters.AddWithValue("$s", cle);
                ins.Parameters.AddWithValue("$n", i + 1);
                ins.Parameters.AddWithValue("$m", missions[i]);
                ins.ExecuteNonQuery();
            }
        }

        internal static HashSet<int> Relancees(SqliteConnection c, long guilde, IEnumerable<string> semaines, SqliteTransaction? t = null)
        {
            var res = new HashSet<int>();
            foreach (string s in semaines)
            {
                var cmd = c.CreateCommand();
                cmd.Transaction = t;
                cmd.CommandText = "SELECT Mission FROM GuildeMissionsRelancees WHERE Guilde = $g AND Semaine = $s;";
                cmd.Parameters.AddWithValue("$g", guilde);
                cmd.Parameters.AddWithValue("$s", s);
                using var r = cmd.ExecuteReader();
                while (r.Read()) res.Add(r.GetInt32(0));
            }
            return res;
        }

        /// <summary>Remplace la mission d'une place, note l'ancienne comme relancée et compte la relance.</summary>
        internal static void Remplacer(SqliteConnection c, long guilde, string cle, int place, int ancienne, int nouvelle, SqliteTransaction t)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"UPDATE GuildeMissionsReserve SET Mission = $n, Faite = 0 WHERE Guilde = $g AND Semaine = $s AND Place = $p;
                                INSERT OR IGNORE INTO GuildeMissionsRelancees (Guilde, Semaine, Mission) VALUES ($g, $s, $a);
                                UPDATE GuildeMissionsSemaine SET Relances = Relances + 1 WHERE Guilde = $g AND Semaine = $s;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$p", place);
            cmd.Parameters.AddWithValue("$a", ancienne);
            cmd.Parameters.AddWithValue("$n", nouvelle);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Les guildes qui ont des missions (une ligne de choix) : celles que la remise du mardi rouvre.</summary>
        internal static List<long> GuildesSuivies(SqliteConnection c)
        {
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT c.Guilde FROM GuildeMissionsChoix c WHERE EXISTS (SELECT 1 FROM Guilds g WHERE g.Id = c.Guilde) ORDER BY c.Guilde;";
            var res = new List<long>();
            try
            {
                using var r = cmd.ExecuteReader();
                while (r.Read()) res.Add(r.GetInt64(0));
            }
            catch (SqliteException)
            {
                // Pas de table Guilds (base d'essai) : toutes les guildes notées.
                cmd.CommandText = "SELECT Guilde FROM GuildeMissionsChoix ORDER BY Guilde;";
                using var r = cmd.ExecuteReader();
                while (r.Read()) res.Add(r.GetInt64(0));
            }
            return res;
        }

        /// <summary>Ajoute des points à la jauge de la semaine, sans dépasser <paramref name="plafond"/> ; rend la jauge après.</summary>
        internal static long AjouterPoints(SqliteConnection c, long guilde, string cle, long points, long plafond, SqliteTransaction t)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"UPDATE GuildeMissionsSemaine SET Points = MIN($max, Points + $a) WHERE Guilde = $g AND Semaine = $s;
                                SELECT Points FROM GuildeMissionsSemaine WHERE Guilde = $g AND Semaine = $s;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$a", Math.Max(0, points));
            cmd.Parameters.AddWithValue("$max", plafond);
            object v = cmd.ExecuteScalar();
            return v is long l ? l : 0;
        }

        // ─── Suivi des objectifs et jalons (étape D1b-281) ───────────────────────

        /// <summary>Le compte de chaque objectif suivi cette semaine (objectif → compte).</summary>
        internal static Dictionary<int, int> Progres(SqliteConnection c, long guilde, string cle, SqliteTransaction? t = null)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = "SELECT Objectif, Compte FROM GuildeMissionsProgres WHERE Guilde = $g AND Semaine = $s;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            var res = new Dictionary<int, int>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) res[r.GetInt32(0)] = r.GetInt32(1);
            return res;
        }

        internal static void EcrireProgres(SqliteConnection c, long guilde, string cle, int objectif, int compte, SqliteTransaction t)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"INSERT INTO GuildeMissionsProgres (Guilde, Semaine, Objectif, Compte) VALUES ($g, $s, $o, $n)
                                ON CONFLICT(Guilde, Semaine, Objectif) DO UPDATE SET Compte = $n;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$o", objectif);
            cmd.Parameters.AddWithValue("$n", compte);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Les jalons déjà atteints cette semaine.</summary>
        internal static HashSet<int> JalonsAtteints(SqliteConnection c, long guilde, string cle, SqliteTransaction? t = null)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = "SELECT Jalon FROM GuildeMissionsJalons WHERE Guilde = $g AND Semaine = $s;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            var res = new HashSet<int>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) res.Add(r.GetInt32(0));
            return res;
        }

        /// <summary>Note un jalon atteint ; faux s'il l'était déjà (deux combats en même temps ne le paient pas deux fois).</summary>
        internal static bool NoterJalon(SqliteConnection c, long guilde, string cle, DonneesMissionsGuilde.Jalon j, long xp,
                                        long personnage, DateTime quand, SqliteTransaction t)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"INSERT OR IGNORE INTO GuildeMissionsJalons (Guilde, Semaine, Jalon, Points, Xp, Reconnaissance, Personnage, Quand)
                                VALUES ($g, $s, $j, $p, $x, $r, $perso, $q);";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$j", j.Id);
            cmd.Parameters.AddWithValue("$p", j.Points);
            cmd.Parameters.AddWithValue("$x", xp);
            cmd.Parameters.AddWithValue("$r", j.Reconnaissance);
            cmd.Parameters.AddWithValue("$perso", personnage);
            cmd.Parameters.AddWithValue("$q", quand.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            return cmd.ExecuteNonQuery() > 0;
        }

        /// <summary>Les reconnaissances gagnées par la guilde (somme de tous ses jalons).</summary>
        internal static long Reconnaissances(SqliteConnection c, long guilde)
        {
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(Reconnaissance), 0) FROM GuildeMissionsJalons WHERE Guilde = $g;";
            cmd.Parameters.AddWithValue("$g", guilde);
            return cmd.ExecuteScalar() is long l ? l : 0;
        }

        /// <summary>Essai (staff) : pose une mission à une place, pas encore faite (sans relance comptée).</summary>
        internal static void Poser(SqliteConnection c, long guilde, string cle, int place, int mission)
        {
            var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE GuildeMissionsReserve SET Mission = $m, Faite = 0 WHERE Guilde = $g AND Semaine = $s AND Place = $p;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$p", place);
            cmd.Parameters.AddWithValue("$m", mission);
            cmd.ExecuteNonQuery();
        }

        internal static void MarquerFaite(SqliteConnection c, long guilde, string cle, int mission, SqliteTransaction t)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = "UPDATE GuildeMissionsReserve SET Faite = 1 WHERE Guilde = $g AND Semaine = $s AND Mission = $m;";
            cmd.Parameters.AddWithValue("$g", guilde);
            cmd.Parameters.AddWithValue("$s", cle);
            cmd.Parameters.AddWithValue("$m", mission);
            cmd.ExecuteNonQuery();
        }

        // ─── Récompenses, événements, inscrits (étape D1b-282) ───────────────────

        private static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? t, string sql, params (string, object)[] p)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = sql;
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v);
            return cmd;
        }

        private static string Date(DateTime quand) => quand.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        internal static void EcrireEvenement(SqliteConnection c, int evenement, bool ouvert, DateTime quand)
            => Cmd(c, null, @"INSERT INTO GuildeMissionsEvenements (Evenement, Ouvert, Quand) VALUES ($e, $o, $q)
                              ON CONFLICT(Evenement) DO UPDATE SET Ouvert = $o, Quand = $q;",
                   ("$e", evenement), ("$o", ouvert ? 1 : 0), ("$q", Date(quand))).ExecuteNonQuery();

        internal static List<int> EvenementsOuverts(SqliteConnection c)
        {
            var res = new List<int>();
            using var r = Cmd(c, null, "SELECT Evenement FROM GuildeMissionsEvenements WHERE Ouvert = 1 ORDER BY Evenement;").ExecuteReader();
            while (r.Read()) res.Add(r.GetInt32(0));
            return res;
        }

        /// <summary>Les missions d'événement déjà faites cette semaine.</summary>
        internal static HashSet<int> SpecialesFaites(SqliteConnection c, long guilde, string cle, SqliteTransaction? t = null)
        {
            var res = new HashSet<int>();
            using var r = Cmd(c, t, "SELECT Mission FROM GuildeMissionsSpeciales WHERE Guilde = $g AND Semaine = $s AND Faite = 1;",
                              ("$g", guilde), ("$s", cle)).ExecuteReader();
            while (r.Read()) res.Add(r.GetInt32(0));
            return res;
        }

        internal static void MarquerSpecialeFaite(SqliteConnection c, long guilde, string cle, int mission, SqliteTransaction t)
            => Cmd(c, t, @"INSERT INTO GuildeMissionsSpeciales (Guilde, Semaine, Mission, Faite) VALUES ($g, $s, $m, 1)
                           ON CONFLICT(Guilde, Semaine, Mission) DO UPDATE SET Faite = 1;",
                   ("$g", guilde), ("$s", cle), ("$m", mission)).ExecuteNonQuery();

        internal static void AjouterParticipant(SqliteConnection c, long guilde, string cle, int mission, long personnage, SqliteTransaction? t = null)
            => Cmd(c, t, "INSERT OR IGNORE INTO GuildeMissionsParticipants (Guilde, Semaine, Mission, Personnage) VALUES ($g, $s, $m, $p);",
                   ("$g", guilde), ("$s", cle), ("$m", mission), ("$p", personnage)).ExecuteNonQuery();

        /// <summary>Note les guildatons de cette mission payés à ce personnage ; faux s'ils l'étaient déjà.</summary>
        internal static bool MarquerPaye(SqliteConnection c, long guilde, string cle, int mission, long personnage, SqliteTransaction? t = null)
            => Cmd(c, t, @"INSERT INTO GuildeMissionsParticipants (Guilde, Semaine, Mission, Personnage, Paye) VALUES ($g, $s, $m, $p, 1)
                           ON CONFLICT(Guilde, Semaine, Mission, Personnage) DO UPDATE SET Paye = 1 WHERE Paye = 0;",
                   ("$g", guilde), ("$s", cle), ("$m", mission), ("$p", personnage)).ExecuteNonQuery() > 0;

        /// <summary>Ceux qui ont fait avancer la mission cette semaine, et ses inscrits.</summary>
        internal static List<long> Participants(SqliteConnection c, long guilde, string cle, int mission, SqliteTransaction? t = null)
        {
            var res = new List<long>();
            using var r = Cmd(c, t, @"SELECT Personnage FROM GuildeMissionsParticipants WHERE Guilde = $g AND Semaine = $s AND Mission = $m
                                      UNION SELECT Personnage FROM GuildeMissionsInscrits WHERE Guilde = $g AND Semaine = $s AND Mission = $m
                                      ORDER BY 1;", ("$g", guilde), ("$s", cle), ("$m", mission)).ExecuteReader();
            while (r.Read()) res.Add(r.GetInt64(0));
            return res;
        }

        /// <summary>Ajoute des guildatons à la semaine d'un membre, plafonnés ; rend ce qui a vraiment été ajouté.</summary>
        internal static int AjouterJetons(SqliteConnection c, long guilde, string cle, long personnage, int jetons, int plafond, SqliteTransaction? t = null)
        {
            int avant = Jetons(c, guilde, cle, personnage, t);
            int plus = Math.Max(0, Math.Min(jetons, plafond - avant));
            if (plus <= 0) return 0;
            Cmd(c, t, @"INSERT INTO GuildeMissionsMembres (Guilde, Semaine, Personnage, Jetons) VALUES ($g, $s, $p, $j)
                        ON CONFLICT(Guilde, Semaine, Personnage) DO UPDATE SET Jetons = Jetons + $j;",
                ("$g", guilde), ("$s", cle), ("$p", personnage), ("$j", plus)).ExecuteNonQuery();
            return plus;
        }

        internal static int Jetons(SqliteConnection c, long guilde, string cle, long personnage, SqliteTransaction? t = null)
            => Cmd(c, t, "SELECT Jetons FROM GuildeMissionsMembres WHERE Guilde = $g AND Semaine = $s AND Personnage = $p;",
                   ("$g", guilde), ("$s", cle), ("$p", personnage)).ExecuteScalar() is long l ? (int)l : 0;

        /// <summary>Les guildatons des semaines finies (avant <paramref name="avant"/>) pas encore remis à ce personnage.</summary>
        internal static List<(long Guilde, string Semaine, int Jetons)> JetonsARemettre(SqliteConnection c, long personnage, string avant, SqliteTransaction? t = null)
        {
            var res = new List<(long, string, int)>();
            using var r = Cmd(c, t, @"SELECT Guilde, Semaine, Jetons FROM GuildeMissionsMembres
                                      WHERE Personnage = $p AND Semaine < $s AND Remis = 0 AND Jetons > 0 ORDER BY Semaine;",
                              ("$p", personnage), ("$s", avant)).ExecuteReader();
            while (r.Read()) res.Add((r.GetInt64(0), r.GetString(1), r.GetInt32(2)));
            return res;
        }

        internal static void MarquerRemis(SqliteConnection c, long guilde, string semaine, long personnage, SqliteTransaction t)
            => Cmd(c, t, "UPDATE GuildeMissionsMembres SET Remis = 1 WHERE Guilde = $g AND Semaine = $s AND Personnage = $p;",
                   ("$g", guilde), ("$s", semaine), ("$p", personnage)).ExecuteNonQuery();

        internal static bool Inscrire(SqliteConnection c, long guilde, string cle, int mission, long personnage, bool oui)
            => Cmd(c, null, oui
                    ? "INSERT OR IGNORE INTO GuildeMissionsInscrits (Guilde, Semaine, Mission, Personnage) VALUES ($g, $s, $m, $p);"
                    : "DELETE FROM GuildeMissionsInscrits WHERE Guilde = $g AND Semaine = $s AND Mission = $m AND Personnage = $p;",
                   ("$g", guilde), ("$s", cle), ("$m", mission), ("$p", personnage)).ExecuteNonQuery() > 0;

        /// <summary>Les inscrits de la semaine : mission → personnages.</summary>
        internal static Dictionary<int, List<long>> Inscrits(SqliteConnection c, long guilde, string cle)
        {
            var res = new Dictionary<int, List<long>>();
            using var r = Cmd(c, null, "SELECT Mission, Personnage FROM GuildeMissionsInscrits WHERE Guilde = $g AND Semaine = $s ORDER BY Mission, Personnage;",
                              ("$g", guilde), ("$s", cle)).ExecuteReader();
            while (r.Read())
            {
                if (!res.TryGetValue(r.GetInt32(0), out var l)) res[r.GetInt32(0)] = l = new List<long>();
                l.Add(r.GetInt64(1));
            }
            return res;
        }

        /// <summary>Note le versement d'une semaine ; faux s'il était déjà fait (une semaine ne paie qu'une fois).</summary>
        internal static bool NoterVersement(SqliteConnection c, long guilde, string semaine, long reconnaissances, int onglet, DateTime quand, SqliteTransaction t)
            => Cmd(c, t, @"INSERT OR IGNORE INTO GuildeMissionsVersements (Guilde, Semaine, Reconnaissances, Onglet, Quand)
                           VALUES ($g, $s, $r, $o, $q);",
                   ("$g", guilde), ("$s", semaine), ("$r", reconnaissances), ("$o", onglet), ("$q", Date(quand))).ExecuteNonQuery() > 0;

        internal static long ReconnaissancesDeLaSemaine(SqliteConnection c, long guilde, string semaine, SqliteTransaction? t = null)
            => Cmd(c, t, "SELECT COALESCE(SUM(Reconnaissance), 0) FROM GuildeMissionsJalons WHERE Guilde = $g AND Semaine = $s;",
                   ("$g", guilde), ("$s", semaine)).ExecuteScalar() is long l ? l : 0;

        /// <summary>
        /// Met des objets dans le coffre de la guilde (table <c>CoffreGuildeObjets</c> de D1b-17), dans cet onglet : une pile
        /// du même objet sans effets reçoit la quantité, sinon une case neuve ; une ligne au journal du coffre.
        /// </summary>
        internal static void VerserAuCoffre(SqliteConnection c, long guilde, int onglet, int gid, int quantite, string nom, long uidNeuf,
                                            DateTime quand, SqliteTransaction t)
        {
            object? pareil = Cmd(c, t, @"SELECT Uid FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o AND Gid = $gid
                                         AND IFNULL(Effets, '') = '' ORDER BY Uid LIMIT 1;",
                                 ("$g", guilde), ("$o", onglet), ("$gid", gid)).ExecuteScalar();
            if (pareil is long uid)
                Cmd(c, t, "UPDATE CoffreGuildeObjets SET Quantite = Quantite + $n WHERE Uid = $u;", ("$n", quantite), ("$u", uid)).ExecuteNonQuery();
            else
                Cmd(c, t, "INSERT INTO CoffreGuildeObjets (Uid, Guilde, Onglet, Gid, Quantite, Effets) VALUES ($u, $g, $o, $gid, $n, '');",
                    ("$u", uidNeuf), ("$g", guilde), ("$o", onglet), ("$gid", gid), ("$n", quantite)).ExecuteNonQuery();
            Cmd(c, t, @"INSERT INTO CoffreGuildeJournal (Guilde, Onglet, Quand, Personnage, Nom, Gid, Quantite, Sens, Vers)
                        VALUES ($g, $o, $q, 0, $nom, $gid, $n, 1, 0);",
                ("$g", guilde), ("$o", onglet), ("$q", new DateTimeOffset(quand).ToUnixTimeMilliseconds()), ("$nom", nom),
                ("$gid", gid), ("$n", quantite)).ExecuteNonQuery();
        }
    }
}
