using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Boites
{
    /// <summary>Une boîte de rangement : son identifiant (uuid), son nom, son icône, son rang (onglet) et ses objets.</summary>
    public sealed record Boite(string Uuid, long Personnage, string Nom, int Icone, int Rang, IReadOnlyList<long> Objets);

    /// <summary>
    /// Les boîtes de rangement de chaque personnage, dans <c>world.db</c> : tables <c>boites</c> et
    /// <c>boites_objets</c>, créées au premier besoin (<c>CREATE … IF NOT EXISTS</c> : la migration se
    /// rejoue sans risque, aucune table existante n'est modifiée). Un objet est rangé par son uid ; il peut
    /// être dans plusieurs boîtes (le client garde une liste de boîtes par objet).
    /// </summary>
    public static class MagasinBoites
    {
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        private static readonly object Verrou = new();
        private static string? _cree;

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS boites (
    Uuid TEXT PRIMARY KEY,
    Personnage INTEGER NOT NULL,
    Nom TEXT NOT NULL,
    Icone INTEGER NOT NULL DEFAULT 1,
    Rang INTEGER NOT NULL DEFAULT 0,
    ModifieLe TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS boites_personnage ON boites(Personnage);
CREATE TABLE IF NOT EXISTS boites_objets (
    Uuid TEXT NOT NULL,
    Uid INTEGER NOT NULL,
    PRIMARY KEY (Uuid, Uid)
);";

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
                    _cree = chaine;
                }
            }
            return c;
        }

        private static string Maintenant() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

        /// <summary>Les boîtes du personnage, dans l'ordre des onglets.</summary>
        public static List<Boite> De(long personnage)
        {
            using var c = Ouvrir();
            var objets = new Dictionary<string, List<long>>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT o.Uuid, o.Uid FROM boites_objets o JOIN boites b ON b.Uuid = o.Uuid WHERE b.Personnage = $p ORDER BY o.rowid";
                cmd.Parameters.AddWithValue("$p", personnage);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!objets.TryGetValue(r.GetString(0), out var l)) objets[r.GetString(0)] = l = new List<long>();
                    l.Add(r.GetInt64(1));
                }
            }
            var boites = new List<Boite>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT Uuid, Nom, Icone, Rang FROM boites WHERE Personnage = $p ORDER BY Rang, rowid";
                cmd.Parameters.AddWithValue("$p", personnage);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string u = r.GetString(0);
                    boites.Add(new Boite(u, personnage, r.GetString(1), r.GetInt32(2), r.GetInt32(3),
                        objets.TryGetValue(u, out var l) ? l : new List<long>()));
                }
            }
            return boites;
        }

        public static Boite? Une(long personnage, string uuid) => De(personnage).FirstOrDefault(b => b.Uuid == uuid);

        public static Boite Creer(long personnage, string uuid, string nom, int icone)
        {
            int rang = De(personnage).Select(b => b.Rang + 1).DefaultIfEmpty(0).Max();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO boites(Uuid, Personnage, Nom, Icone, Rang, ModifieLe) VALUES($u,$p,$n,$i,$r,$m)";
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$n", nom);
            cmd.Parameters.AddWithValue("$i", icone);
            cmd.Parameters.AddWithValue("$r", rang);
            cmd.Parameters.AddWithValue("$m", Maintenant());
            cmd.ExecuteNonQuery();
            return new Boite(uuid, personnage, nom, icone, rang, new List<long>());
        }

        public static bool Modifier(long personnage, string uuid, string nom, int icone)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE boites SET Nom=$n, Icone=$i, ModifieLe=$m WHERE Uuid=$u AND Personnage=$p";
            cmd.Parameters.AddWithValue("$n", nom);
            cmd.Parameters.AddWithValue("$i", icone);
            cmd.Parameters.AddWithValue("$m", Maintenant());
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteNonQuery() > 0;
        }

        /// <summary>Retire la boîte du personnage et ce qu'elle rangeait (les objets restent dans le sac).</summary>
        public static bool Retirer(long personnage, string uuid)
        {
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM boites WHERE Uuid=$u AND Personnage=$p";
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            bool fait = cmd.ExecuteNonQuery() > 0;
            if (fait)
            {
                cmd.CommandText = "DELETE FROM boites_objets WHERE Uuid=$u";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return fait;
        }

        /// <summary>Range ces objets dans la boîte (déjà rangés : ignorés). Rend les uids nouvellement rangés.</summary>
        public static List<long> Ranger(string uuid, IEnumerable<long> uids)
        {
            var faits = new List<long>();
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO boites_objets(Uuid, Uid) VALUES($u,$o)";
            var pu = cmd.Parameters.Add("$u", SqliteType.Text);
            var po = cmd.Parameters.Add("$o", SqliteType.Integer);
            foreach (long uid in uids.Distinct())
            {
                pu.Value = uuid; po.Value = uid;
                if (cmd.ExecuteNonQuery() > 0) faits.Add(uid);
            }
            tx.Commit();
            return faits;
        }

        /// <summary>Sort ces objets de la boîte. Rend les uids qui y étaient.</summary>
        public static List<long> Sortir(string uuid, IEnumerable<long> uids)
        {
            var faits = new List<long>();
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM boites_objets WHERE Uuid=$u AND Uid=$o";
            var pu = cmd.Parameters.Add("$u", SqliteType.Text);
            var po = cmd.Parameters.Add("$o", SqliteType.Integer);
            foreach (long uid in uids.Distinct())
            {
                pu.Value = uuid; po.Value = uid;
                if (cmd.ExecuteNonQuery() > 0) faits.Add(uid);
            }
            tx.Commit();
            return faits;
        }

        /// <summary>Oublie les objets rangés qui ne sont plus dans le sac du personnage (vendus, jetés, consommés).</summary>
        public static int Nettoyer(long personnage, ISet<long> sac)
        {
            int n = 0;
            foreach (var b in De(personnage))
            {
                var partis = b.Objets.Where(u => !sac.Contains(u)).ToList();
                if (partis.Count > 0) n += Sortir(b.Uuid, partis).Count;
            }
            return n;
        }

        /// <summary>Les uids du sac du personnage (table CharacterItems).</summary>
        public static HashSet<long> Sac(long personnage)
        {
            var sac = new HashSet<long>();
            using var c = new SqliteConnection(Chaine());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Uid FROM CharacterItems WHERE CharacterId = $p";
            cmd.Parameters.AddWithValue("$p", personnage);
            try
            {
                using var r = cmd.ExecuteReader();
                while (r.Read()) sac.Add(r.GetInt64(0));
            }
            catch (SqliteException) { }
            return sac;
        }
    }
}
