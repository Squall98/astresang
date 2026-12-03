using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>Un objet d'un préréglage : l'emplacement où il se porte, son uid et son modèle.</summary>
    public sealed record ObjetPrereglage(int Position, long Uid, int Modele);

    /// <summary>Un préréglage d'équipement (fenêtre « Ensembles ») : son nom, son icône et ses objets.</summary>
    public sealed record Prereglage(string Uuid, long Personnage, string Nom, int Icone,
                                    IReadOnlyList<ObjetPrereglage> Objets, DateTime ModifieLe, int Rang,
                                    bool Favori = false)
    {
        /// <summary>Les points placés, par caractéristique (étape D1b-133) ; null : l'ensemble n'en a pas à lui.</summary>
        public IReadOnlyDictionary<int, int>? Points { get; init; }

        /// <summary>Les sorts choisis et leurs cases de barre ; null : l'ensemble n'en a pas à lui.</summary>
        public IReadOnlyDictionary<int, IReadOnlyList<int>>? Sorts { get; init; }

        /// <summary>L'uuid de la tenue liée ; vide : aucune.</summary>
        public string Tenue { get; init; } = "";
    }

    /// <summary>
    /// Les préréglages de chaque personnage, dans <c>world.db</c> (table <c>prereglages</c>, créée au
    /// premier besoin). Les objets sont gardés par uid : appliquer un préréglage remet chacun à sa place
    /// s'il est encore dans le sac du personnage.
    /// </summary>
    public static class MagasinPrereglages
    {
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        /// <summary>Garde-fou : au plus tant de préréglages par personnage.</summary>
        public const int Maximum = 50;

        private static readonly object Verrou = new();
        private static string? _cree;

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS prereglages (
    Uuid TEXT PRIMARY KEY,
    Personnage INTEGER NOT NULL,
    Nom TEXT NOT NULL,
    Icone INTEGER NOT NULL DEFAULT 0,
    Objets TEXT NOT NULL DEFAULT '',
    ModifieLe TEXT NOT NULL,
    Rang INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS prereglages_personnage ON prereglages(Personnage);";

        /// <summary>Colonnes ajoutées après la première version de la table (D1b-62 : le favori).</summary>
        internal static readonly (string Colonne, string Definition)[] Ajouts =
        {
            ("Favori", "INTEGER NOT NULL DEFAULT 0"),
            ("Points", "TEXT NOT NULL DEFAULT ''"),     // D1b-133
            ("Sorts", "TEXT NOT NULL DEFAULT ''"),
            ("Tenue", "TEXT NOT NULL DEFAULT ''"),
        };

        internal static SqliteConnection Ouvrir()
        {
            string chaine = Chaine();
            var c = new SqliteConnection(chaine);
            c.Open();
            lock (Verrou)
            {
                if (_cree != chaine)
                {
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = Schema;
                    cmd.ExecuteNonQuery();
                    var presentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    cmd.CommandText = "PRAGMA table_info(prereglages)";
                    using (var r = cmd.ExecuteReader())
                        while (r.Read()) presentes.Add(r.GetString(1));
                    foreach (var (col, def) in Ajouts)
                    {
                        if (presentes.Contains(col)) continue;
                        cmd.CommandText = $"ALTER TABLE prereglages ADD COLUMN {col} {def}";
                        cmd.ExecuteNonQuery();
                    }
                    _cree = chaine;
                }
            }
            return c;
        }

        internal static string Ecrire(IEnumerable<ObjetPrereglage> objets)
            => string.Join(";", objets.Select(o => $"{o.Position}:{o.Uid}:{o.Modele}"));

        internal static List<ObjetPrereglage> Lire(string texte)
        {
            var l = new List<ObjetPrereglage>();
            foreach (var morceau in (texte ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = morceau.Split(':');
                if (p.Length == 3 && int.TryParse(p[0], out int pos) && long.TryParse(p[1], out long uid)
                    && int.TryParse(p[2], out int mod))
                    l.Add(new ObjetPrereglage(pos, uid, mod));
            }
            return l;
        }

        private static Prereglage Ligne(SqliteDataReader r) => new(
            r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetInt32(3), Lire(r.GetString(4)),
            DateTime.Parse(r.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), r.GetInt32(6), r.GetInt64(7) != 0)
        {
            Points = ContenuPrereglage.LirePoints(r.GetString(8)),
            Sorts = ContenuPrereglage.LireSorts(r.GetString(9)),
            Tenue = r.GetString(10),
        };

        public static List<Prereglage> De(long personnage)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Uuid, Personnage, Nom, Icone, Objets, ModifieLe, Rang, Favori, Points, Sorts, Tenue FROM prereglages WHERE Personnage=$p ORDER BY Rang, ModifieLe";
            cmd.Parameters.AddWithValue("$p", personnage);
            using var r = cmd.ExecuteReader();
            var l = new List<Prereglage>();
            while (r.Read()) l.Add(Ligne(r));
            return l;
        }

        public static Prereglage? Un(long personnage, string uuid)
            => De(personnage).FirstOrDefault(p => p.Uuid == uuid);

        public static Prereglage Creer(long personnage, string uuid, string nom, int icone, IEnumerable<ObjetPrereglage> objets,
                                       IReadOnlyDictionary<int, int>? points = null,
                                       IReadOnlyDictionary<int, IReadOnlyList<int>>? sorts = null, string tenue = "")
        {
            var liste = objets.ToList();
            int rang = De(personnage).Count;
            var maintenant = DateTime.UtcNow;
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO prereglages(Uuid, Personnage, Nom, Icone, Objets, ModifieLe, Rang, Points, Sorts, Tenue) VALUES($u,$p,$n,$i,$o,$m,$r,$pt,$so,$t)";
            cmd.Parameters.AddWithValue("$pt", ContenuPrereglage.EcrirePoints(points));
            cmd.Parameters.AddWithValue("$so", ContenuPrereglage.EcrireSorts(sorts));
            cmd.Parameters.AddWithValue("$t", tenue);
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$n", string.IsNullOrWhiteSpace(nom) ? "Ensemble" : nom.Trim());
            cmd.Parameters.AddWithValue("$i", icone);
            cmd.Parameters.AddWithValue("$o", Ecrire(liste));
            cmd.Parameters.AddWithValue("$m", maintenant.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$r", rang);
            cmd.ExecuteNonQuery();
            return new Prereglage(uuid, personnage, string.IsNullOrWhiteSpace(nom) ? "Ensemble" : nom.Trim(), icone, liste, maintenant, rang)
            {
                Points = points, Sorts = sorts, Tenue = tenue,
            };
        }

        /// <summary>« Sauvegarder » (D1b-133) : objets, points, sorts et tenue d'un coup. Faux : pas à lui.</summary>
        internal static bool ChangerContenu(Prereglage p)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE prereglages SET Objets=$o, Points=$pt, Sorts=$so, Tenue=$t, ModifieLe=$m WHERE Uuid=$u AND Personnage=$p";
            cmd.Parameters.AddWithValue("$o", Ecrire(p.Objets));
            cmd.Parameters.AddWithValue("$pt", ContenuPrereglage.EcrirePoints(p.Points));
            cmd.Parameters.AddWithValue("$so", ContenuPrereglage.EcrireSorts(p.Sorts));
            cmd.Parameters.AddWithValue("$t", p.Tenue);
            cmd.Parameters.AddWithValue("$m", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$u", p.Uuid);
            cmd.Parameters.AddWithValue("$p", p.Personnage);
            return cmd.ExecuteNonQuery() > 0;
        }

        private static bool Modifier(long personnage, string uuid, string colonne, object valeur)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"UPDATE prereglages SET {colonne}=$v, ModifieLe=$m WHERE Uuid=$u AND Personnage=$p";
            cmd.Parameters.AddWithValue("$v", valeur);
            cmd.Parameters.AddWithValue("$m", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteNonQuery() > 0;
        }

        public static bool Renommer(long personnage, string uuid, string nom)
            => !string.IsNullOrWhiteSpace(nom) && Modifier(personnage, uuid, "Nom", nom.Trim());

        /// <summary>« Sauvegarder » (D1b-99) : seule la date de l'ensemble avance (le reste est déjà gardé). Faux : pas à lui.</summary>
        public static bool Toucher(long personnage, string uuid)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE prereglages SET ModifieLe=$m WHERE Uuid=$u AND Personnage=$p";
            cmd.Parameters.AddWithValue("$m", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteNonQuery() > 0;
        }

        public static bool ChangerFavori(long personnage, string uuid, bool favori) => Modifier(personnage, uuid, "Favori", favori ? 1 : 0);

        public static bool ChangerIcone(long personnage, string uuid, int icone) => Modifier(personnage, uuid, "Icone", icone);

        public static bool ChangerObjets(long personnage, string uuid, IEnumerable<ObjetPrereglage> objets)
            => Modifier(personnage, uuid, "Objets", Ecrire(objets));

        public static bool Supprimer(long personnage, string uuid)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM prereglages WHERE Uuid=$u AND Personnage=$p";
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteNonQuery() > 0;
        }
    }
}
