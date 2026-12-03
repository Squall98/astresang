using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Les offres de l'HDV, dans <c>world.db</c> (table <c>hdv_offres</c>, créée au premier besoin).
    /// D1b-12 ne fait que lire ; D1b-13 (vendre, acheter, retirer) écrit, en passant par
    /// <c>GardeTransactions</c>. Une offre = un lot (1, 10, 100 ou 1000) d'un objet, à un prix.
    /// L'objet est sorti de l'inventaire du vendeur : son uid et ses effets voyagent avec l'offre,
    /// au même format que <c>CharacterItems.Effects</c>, et les ventes continuent vendeur déconnecté.
    /// </summary>
    public static class MagasinHdv
    {
        public sealed record Offre(long Id, int Hdv, long Compte, long Personnage, long Uid, int Gid,
                                   int Quantite, long Prix, string Effets, long MiseEnVente, long Expire);

        /// <summary>La base des offres ; remplacée dans les tests.</summary>
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        private static readonly object Verrou = new();
        private static string? _cree;

        /// <summary>Le nom de la table des offres (celui inscrit dans <c>DatabaseManager.TablesDObjets</c>).</summary>
        internal const string TableOffres = "hdv_offres";

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS hdv_offres (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Hdv INTEGER NOT NULL,
    Compte INTEGER NOT NULL,
    Personnage INTEGER NOT NULL,
    Uid INTEGER NOT NULL,
    Gid INTEGER NOT NULL,
    Quantite INTEGER NOT NULL,
    Prix INTEGER NOT NULL,
    Effets TEXT NOT NULL DEFAULT '[]',
    MiseEnVente INTEGER NOT NULL,
    Expire INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS hdv_offres_gid ON hdv_offres(Hdv, Gid);
CREATE INDEX IF NOT EXISTS hdv_offres_compte ON hdv_offres(Compte, Hdv);
CREATE TABLE IF NOT EXISTS hdv_ventes (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Hdv INTEGER NOT NULL,
    Vendeur INTEGER NOT NULL,
    VendeurPerso INTEGER NOT NULL,
    Acheteur INTEGER NOT NULL,
    AcheteurPerso INTEGER NOT NULL,
    Gid INTEGER NOT NULL,
    Quantite INTEGER NOT NULL,
    Prix INTEGER NOT NULL,
    Effets TEXT NOT NULL DEFAULT '[]',
    Quand INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS hdv_ventes_gid ON hdv_ventes(Gid, Quand);
CREATE INDEX IF NOT EXISTS hdv_ventes_vendeur ON hdv_ventes(Vendeur, Quand);
-- D1b-66 : les invendus rendus (onglet « Invendus » de l'historique) et la dernière présence du
-- compte (résumé des ventes faites pendant son absence).
CREATE TABLE IF NOT EXISTS hdv_invendus (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Hdv INTEGER NOT NULL,
    Compte INTEGER NOT NULL,
    Personnage INTEGER NOT NULL,
    Gid INTEGER NOT NULL,
    Quantite INTEGER NOT NULL,
    Prix INTEGER NOT NULL,
    Effets TEXT NOT NULL DEFAULT '[]',
    Quand INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS hdv_invendus_compte ON hdv_invendus(Compte, Quand);
CREATE TABLE IF NOT EXISTS hdv_vu (Compte INTEGER PRIMARY KEY, Quand INTEGER NOT NULL);
-- La banque du compte (D1b-14, mêmes colonnes) : les kamas d'une vente et les invendus y arrivent.
CREATE TABLE IF NOT EXISTS BanqueObjets (Uid INTEGER PRIMARY KEY, Compte INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantite INTEGER NOT NULL DEFAULT 1, Effets TEXT);
CREATE INDEX IF NOT EXISTS BanqueObjetsCompte ON BanqueObjets (Compte);
CREATE TABLE IF NOT EXISTS BanqueKamas (Compte INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL DEFAULT 0);";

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

        /// <summary>Les objets (gid) en vente dans cet HDV pour un type d'objet, triés.</summary>
        public static List<int> ObjetsEnVente(int hdv, int typeObjet, long maintenant)
        {
            var gids = new List<int>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT DISTINCT o.Gid FROM hdv_offres o JOIN ItemTemplates t ON t.Id = o.Gid
                              WHERE o.Hdv = $h AND t.Type = $t AND o.Expire > $m ORDER BY o.Gid;";
            q.Parameters.AddWithValue("$h", hdv);
            q.Parameters.AddWithValue("$t", typeObjet);
            q.Parameters.AddWithValue("$m", maintenant);
            using var r = q.ExecuteReader();
            while (r.Read()) gids.Add(r.GetInt32(0));
            return gids;
        }

        /// <summary>Les offres d'un objet dans cet HDV, les moins chères d'abord.</summary>
        public static List<Offre> OffresDe(int hdv, int gid, long maintenant)
            => Lire("o.Hdv = $h AND o.Gid = $g AND o.Expire > $m ORDER BY o.Prix, o.Id",
                    ("$h", hdv), ("$g", gid), ("$m", maintenant));

        /// <summary>Les offres d'un compte dans cet HDV (onglet Vendre), expirées comprises.</summary>
        public static List<Offre> OffresDuCompte(int hdv, long compte)
            => Lire("o.Hdv = $h AND o.Compte = $c ORDER BY o.Id", ("$h", hdv), ("$c", compte));

        /// <summary>Le type (ItemTemplates.Type) d'un objet, ou 0.</summary>
        public static int TypeDe(int gid)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Type FROM ItemTemplates WHERE Id = $g;";
            q.Parameters.AddWithValue("$g", gid);
            object? v = q.ExecuteScalar();
            return v is long l ? (int)l : 0;
        }

        /// <summary>Le niveau d'un objet (<c>level</c> de ses données), 0 s'il est inconnu (D1b-66 : niveau maximum de l'HDV).</summary>
        public static int NiveauDe(int gid)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT json_extract(Data, '$.level') FROM ItemTemplates WHERE Id = $g AND json_valid(Data);";
            q.Parameters.AddWithValue("$g", gid);
            object? v = q.ExecuteScalar();
            return v is long l ? (int)l : 0;
        }

        /// <summary>Ajoute une offre (D1b-13 ; ici pour les tests et les essais).</summary>
        public static long Ajouter(Offre o)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"INSERT INTO hdv_offres (Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, Effets, MiseEnVente, Expire)
                                VALUES ($h, $c, $p, $u, $g, $q, $x, $e, $d, $f); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$h", o.Hdv);
            cmd.Parameters.AddWithValue("$c", o.Compte);
            cmd.Parameters.AddWithValue("$p", o.Personnage);
            cmd.Parameters.AddWithValue("$u", o.Uid);
            cmd.Parameters.AddWithValue("$g", o.Gid);
            cmd.Parameters.AddWithValue("$q", o.Quantite);
            cmd.Parameters.AddWithValue("$x", o.Prix);
            cmd.Parameters.AddWithValue("$e", string.IsNullOrEmpty(o.Effets) ? "[]" : o.Effets);
            cmd.Parameters.AddWithValue("$d", o.MiseEnVente);
            cmd.Parameters.AddWithValue("$f", o.Expire);
            return (long)cmd.ExecuteScalar()!;
        }

        private static List<Offre> Lire(string ou, params (string Nom, object Valeur)[] p)
        {
            var liste = new List<Offre>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT o.Id, o.Hdv, o.Compte, o.Personnage, o.Uid, o.Gid, o.Quantite, o.Prix, o.Effets, o.MiseEnVente, o.Expire " +
                            "FROM hdv_offres o WHERE " + ou + ";";
            foreach (var (nom, valeur) in p) q.Parameters.AddWithValue(nom, valeur);
            using var r = q.ExecuteReader();
            while (r.Read())
                liste.Add(new Offre(r.GetInt64(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5),
                                    r.GetInt32(6), r.GetInt64(7), r.GetString(8), r.GetInt64(9), r.GetInt64(10)));
            return liste;
        }
    }
}
