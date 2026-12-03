using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Où est une monture : à l'étable, sur le personnage (un objet du sac ou porté), à l'enclos (plus tard).</summary>
    public static class LieuMonture
    {
        public const string Etable = "etable";
        public const string Objet = "objet";
        public const string Enclos = "enclos";
    }

    /// <summary>Une ligne de la table <c>Rides</c> : une monture et tout son état d'élevage.</summary>
    public sealed record Monture
    {
        public long Id { get; init; }
        public long Personnage { get; init; }
        /// <summary>Le modèle du client (RidesDataRoot).</summary>
        public int Modele { get; init; }
        /// <summary>L'objet lié (331 à 333).</summary>
        public int Objet { get; init; }
        public string? Nom { get; init; }
        /// <summary>0 mâle, 1 femelle.</summary>
        public int Sexe { get; init; }
        public int Niveau { get; init; } = 1;
        public long Xp { get; init; }
        public int Serenite { get; init; }
        public int Endurance { get; init; }
        public int Maturite { get; init; }
        public int Amour { get; init; }
        /// <summary>Les effets de capacité (3823 à 3828).</summary>
        public IReadOnlyList<int> Capacites { get; init; } = Array.Empty<int>();
        public bool Fertile { get; init; }
        public bool Senile { get; init; }
        public int Reproductions { get; init; }
        public long? Pere { get; init; }
        public long? Mere { get; init; }
        public int? PereModele { get; init; }
        public int? MereModele { get; init; }
        public string Lieu { get; init; } = LieuMonture.Etable;
        public long? ObjetUid { get; init; }
        /// <summary>Les effets de l'objet hors bonus, niveau et XP (jauges, marques…), rendus tels quels au retrait.</summary>
        public string? EffetsObjet { get; init; }
        public string? Origine { get; init; }
        public string Cree { get; init; } = "";
        /// <summary>Le n° de l'enclos (1 à 6) quand elle y est (étape D1b-293) ; null : l'enclos 1.</summary>
        public int? Enclos { get; init; }
    }

    /// <summary>
    /// La table <c>Rides</c> (montures de l'élevage) et <c>RidesPersonnage</c> (part d'XP, à pied) de world.db,
    /// créées par le module (étape D1b-291), jamais par <c>DatabaseManager</c>.
    /// </summary>
    internal static class MagasinMontures
    {
        /// <summary>Les tests passent leur propre base.</summary>
        internal static string? ConnexionPourTests { get; set; }

        private static readonly ConcurrentDictionary<long, bool> APiedCache = new();

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS Rides (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Personnage INTEGER NOT NULL,
    Modele INTEGER NOT NULL,
    Objet INTEGER NOT NULL,
    Nom TEXT,
    Sexe INTEGER NOT NULL DEFAULT 0,
    Niveau INTEGER NOT NULL DEFAULT 1,
    Xp INTEGER NOT NULL DEFAULT 0,
    Serenite INTEGER NOT NULL DEFAULT 0,
    Endurance INTEGER NOT NULL DEFAULT 0,
    Maturite INTEGER NOT NULL DEFAULT 0,
    Amour INTEGER NOT NULL DEFAULT 0,
    Capacites TEXT NOT NULL DEFAULT '',
    Fertile INTEGER NOT NULL DEFAULT 0,
    Senile INTEGER NOT NULL DEFAULT 0,
    Reproductions INTEGER NOT NULL DEFAULT 0,
    Pere INTEGER,
    Mere INTEGER,
    PereModele INTEGER,
    MereModele INTEGER,
    Lieu TEXT NOT NULL DEFAULT 'etable',
    ObjetUid INTEGER,
    EffetsObjet TEXT,
    Origine TEXT,
    Cree TEXT NOT NULL,
    Enclos INTEGER
);
CREATE INDEX IF NOT EXISTS IX_Rides_Personnage ON Rides (Personnage, Lieu);
CREATE INDEX IF NOT EXISTS IX_Rides_ObjetUid ON Rides (ObjetUid);
CREATE TABLE IF NOT EXISTS RidesPersonnage (
    Personnage INTEGER PRIMARY KEY,
    XpPourcent INTEGER NOT NULL DEFAULT 0,
    APied INTEGER NOT NULL DEFAULT 0
);";

        private static readonly ConcurrentDictionary<string, bool> Migrees = new();

        internal static SqliteConnection Ouvrir()
        {
            string chaine = ConnexionPourTests ?? DatabaseManager.WorldConnectionString;
            var c = new SqliteConnection(chaine);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = Schema;
            cmd.ExecuteNonQuery();
            if (!Migrees.ContainsKey(chaine))
            {
                // Étape D1b-293 : la colonne Enclos (n° de l'enclos) sur une table Rides d'avant.
                var col = c.CreateCommand();
                col.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Rides') WHERE name = 'Enclos';";
                if ((long)col.ExecuteScalar()! == 0)
                {
                    var alt = c.CreateCommand();
                    alt.CommandText = "ALTER TABLE Rides ADD COLUMN Enclos INTEGER;";
                    alt.ExecuteNonQuery();
                }
                var ec = c.CreateCommand();
                ec.CommandText = MagasinEnclos.Schema + CompteursMontures.Schema;   // D1b-294 : compteurs des naissances
                ec.ExecuteNonQuery();
                Migrees[chaine] = true;
            }
            return c;
        }

        /// <summary>Crée les tables (au démarrage du module).</summary>
        internal static void Preparer()
        {
            using var c = Ouvrir();
        }

        internal static void OublierCache() => APiedCache.Clear();

        // ── Rides ────────────────────────────────────────────────────────────────────────────────

        internal static long Ajouter(Monture m, SqliteConnection? cx = null, SqliteTransaction? tx = null)
        {
            using var propre = cx == null ? Ouvrir() : null;
            var c = cx ?? propre!;
            var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO Rides (Personnage, Modele, Objet, Nom, Sexe, Niveau, Xp, Serenite, Endurance, Maturite, Amour,
                                    Capacites, Fertile, Senile, Reproductions, Pere, Mere, PereModele, MereModele, Lieu, ObjetUid,
                                    EffetsObjet, Origine, Cree, Enclos)
                                VALUES ($p, $mo, $o, $n, $s, $ni, $x, $se, $en, $ma, $am, $ca, $f, $sn, $r, $pe, $me, $pm, $mm, $l, $u, $e, $or, $cr, $ec);
                                SELECT last_insert_rowid();";
            Parametres(cmd, m);
            return (long)cmd.ExecuteScalar()!;
        }

        internal static void Ecrire(Monture m, SqliteConnection? cx = null, SqliteTransaction? tx = null)
        {
            using var propre = cx == null ? Ouvrir() : null;
            var c = cx ?? propre!;
            var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"UPDATE Rides SET Personnage = $p, Modele = $mo, Objet = $o, Nom = $n, Sexe = $s, Niveau = $ni, Xp = $x,
                                    Serenite = $se, Endurance = $en, Maturite = $ma, Amour = $am, Capacites = $ca, Fertile = $f,
                                    Senile = $sn, Reproductions = $r, Pere = $pe, Mere = $me, PereModele = $pm, MereModele = $mm,
                                    Lieu = $l, ObjetUid = $u, EffetsObjet = $e, Origine = $or, Cree = $cr, Enclos = $ec
                                WHERE Id = $id;";
            Parametres(cmd, m);
            cmd.Parameters.AddWithValue("$id", m.Id);
            cmd.ExecuteNonQuery();
        }

        private static void Parametres(SqliteCommand cmd, Monture m)
        {
            object N(object? v) => v ?? DBNull.Value;
            cmd.Parameters.AddWithValue("$p", m.Personnage);
            cmd.Parameters.AddWithValue("$mo", m.Modele);
            cmd.Parameters.AddWithValue("$o", m.Objet);
            cmd.Parameters.AddWithValue("$n", N(m.Nom));
            cmd.Parameters.AddWithValue("$s", m.Sexe);
            cmd.Parameters.AddWithValue("$ni", m.Niveau);
            cmd.Parameters.AddWithValue("$x", m.Xp);
            cmd.Parameters.AddWithValue("$se", m.Serenite);
            cmd.Parameters.AddWithValue("$en", m.Endurance);
            cmd.Parameters.AddWithValue("$ma", m.Maturite);
            cmd.Parameters.AddWithValue("$am", m.Amour);
            cmd.Parameters.AddWithValue("$ca", string.Join(",", m.Capacites));
            cmd.Parameters.AddWithValue("$f", m.Fertile ? 1 : 0);
            cmd.Parameters.AddWithValue("$sn", m.Senile ? 1 : 0);
            cmd.Parameters.AddWithValue("$r", m.Reproductions);
            cmd.Parameters.AddWithValue("$pe", N(m.Pere));
            cmd.Parameters.AddWithValue("$me", N(m.Mere));
            cmd.Parameters.AddWithValue("$pm", N(m.PereModele));
            cmd.Parameters.AddWithValue("$mm", N(m.MereModele));
            cmd.Parameters.AddWithValue("$l", m.Lieu);
            cmd.Parameters.AddWithValue("$u", N(m.ObjetUid));
            cmd.Parameters.AddWithValue("$e", N(m.EffetsObjet));
            cmd.Parameters.AddWithValue("$or", N(m.Origine));
            cmd.Parameters.AddWithValue("$ec", N(m.Enclos));
            cmd.Parameters.AddWithValue("$cr", string.IsNullOrEmpty(m.Cree)
                ? DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : m.Cree);
        }

        internal static Monture? Lire(long id) => Chercher("Id = $v", id).FirstOrDefault();

        /// <summary>La monture liée à un objet (déjà passée par l'étable), s'il y en a une.</summary>
        internal static Monture? DeLObjet(long uid) => Chercher("ObjetUid = $v AND Lieu = 'objet'", uid).FirstOrDefault();

        internal static List<Monture> DeLEtable(long personnage)
            => Chercher("Personnage = $v AND Lieu = 'etable'", personnage);

        internal static int CompterEtable(long personnage) => DeLEtable(personnage).Count;

        /// <summary>Les montures d'un enclos (étape D1b-293) ; une monture d'enclos sans n° est dans l'enclos 1.</summary>
        internal static List<Monture> DeLEnclos(long personnage, int numero)
            => Chercher("Personnage = $v AND Lieu = 'enclos'", personnage).Where(m => (m.Enclos ?? 1) == numero).ToList();

        private static List<Monture> Chercher(string ou, long v)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, Personnage, Modele, Objet, Nom, Sexe, Niveau, Xp, Serenite, Endurance, Maturite, Amour, Capacites, " +
                              "Fertile, Senile, Reproductions, Pere, Mere, PereModele, MereModele, Lieu, ObjetUid, EffetsObjet, Origine, Cree, Enclos " +
                              $"FROM Rides WHERE {ou} ORDER BY Id;";
            cmd.Parameters.AddWithValue("$v", v);
            var l = new List<Monture>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long? NL(int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
                int? NI(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
                string? NS(int i) => r.IsDBNull(i) ? null : r.GetString(i);
                l.Add(new Monture
                {
                    Id = r.GetInt64(0), Personnage = r.GetInt64(1), Modele = r.GetInt32(2), Objet = r.GetInt32(3), Nom = NS(4),
                    Sexe = r.GetInt32(5), Niveau = r.GetInt32(6), Xp = r.GetInt64(7), Serenite = r.GetInt32(8),
                    Endurance = r.GetInt32(9), Maturite = r.GetInt32(10), Amour = r.GetInt32(11),
                    Capacites = (NS(12) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList(),
                    Fertile = r.GetInt32(13) != 0, Senile = r.GetInt32(14) != 0, Reproductions = r.GetInt32(15),
                    Pere = NL(16), Mere = NL(17), PereModele = NI(18), MereModele = NI(19), Lieu = r.GetString(20),
                    ObjetUid = NL(21), EffetsObjet = NS(22), Origine = NS(23), Cree = r.GetString(24), Enclos = NI(25),
                });
            }
            return l;
        }

        // ── Personnage : part d'XP, à pied ─────────────────────────────────────────────────────────

        internal static int Pourcent(long personnage) => LirePerso(personnage, "XpPourcent");

        internal static void FixerPourcent(long personnage, int pourcent) => EcrirePerso(personnage, "XpPourcent", pourcent);

        /// <summary>Le personnage est descendu de sa monture (lu une fois puis gardé en mémoire).</summary>
        internal static bool APied(long personnage)
        {
            if (personnage == 0) return false;
            if (APiedCache.TryGetValue(personnage, out bool v)) return v;
            try { v = LirePerso(personnage, "APied") != 0; }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] État « à pied » de {personnage} illisible : {e.Message}");
                return false;
            }
            APiedCache[personnage] = v;
            return v;
        }

        internal static void FixerAPied(long personnage, bool aPied)
        {
            EcrirePerso(personnage, "APied", aPied ? 1 : 0);
            APiedCache[personnage] = aPied;
        }

        private static int LirePerso(long personnage, string colonne)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {colonne} FROM RidesPersonnage WHERE Personnage = $p;";
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteScalar() is long l ? (int)l : 0;
        }

        private static void EcrirePerso(long personnage, string colonne, int valeur)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = $@"INSERT INTO RidesPersonnage (Personnage, {colonne}) VALUES ($p, $v)
                                 ON CONFLICT(Personnage) DO UPDATE SET {colonne} = $v;";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$v", valeur);
            cmd.ExecuteNonQuery();
        }
    }
}
