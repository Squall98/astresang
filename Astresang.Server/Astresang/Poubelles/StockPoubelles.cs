using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Poubelles
{
    /// <summary>
    /// Ce que gardent les poubelles publiques (étape D1b-129) : un rangement par poubelle, c'est-à-dire par
    /// élément de carte (une poubelle de bord de carte porte le même numéro vue des deux cartes).
    /// </summary>
    /// <remarks>
    /// Un objet est dans la poubelle OU dans un sac, jamais les deux : chaque geste lit et écrit dans une
    /// seule transaction, qui prend la base en écriture dès son début. Deux joueurs qui prennent le même
    /// objet passent l'un après l'autre, et le second ne trouve plus rien. L'objet garde son uid et ses
    /// effets tels qu'en base (lignes cachées comprises), comme à la banque.
    /// </remarks>
    public sealed class StockPoubelles
    {
        public const string Table = "PoubelleObjets";

        /// <summary>Le donneur d'uid regarde aussi les poubelles (D1b-46), dès le chargement du serveur.</summary>
        [ModuleInitializer]
        internal static void InscrireLaTable() => DatabaseManager.InscrireTableDObjets(Table);

        public enum Refus { Aucun, Absent, Pleine }

        /// <summary>Ce qui a bougé : la part, la ligne du côté de la poubelle, et ce qui reste au départ.</summary>
        public sealed record Geste(Refus Refus, HavenBagStore.StoredItem? Part = null, HavenBagStore.StoredItem? DansLaPoubelle = null,
                                   int Reste = 0, RegroupementPiles.Arrivee? Sac = null)
        {
            public bool Fait => Refus == Refus.Aucun;
        }

        private readonly string _connexion;

        public StockPoubelles(string connexion) => _connexion = connexion;

        /// <summary>Le donneur d'uid neuf (les tests le remplacent).</summary>
        public Func<long> UidNeuf { get; set; } = DatabaseManager.NextItemUid;

        private static StockPoubelles? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        public static StockPoubelles Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        public static StockPoubelles Creer(string connexion)
        {
            var stock = new StockPoubelles(connexion);
            using var c = stock.Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = $@"
                CREATE TABLE IF NOT EXISTS {Table} (
                    Uid      INTEGER PRIMARY KEY,
                    Element  INTEGER NOT NULL,
                    Gid      INTEGER NOT NULL,
                    Quantite INTEGER NOT NULL DEFAULT 1,
                    Effets   TEXT);
                CREATE INDEX IF NOT EXISTS PoubelleObjetsElement ON {Table} (Element);";
            t.ExecuteNonQuery();
            return stock;
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        public List<HavenBagStore.StoredItem> Contenu(int poubelle)
        {
            using var c = Ouvrir();
            return ContenuDe(c, null, poubelle);
        }

        public HavenBagStore.StoredItem? Objet(int poubelle, long uid)
        {
            using var c = Ouvrir();
            return DeLaPoubelle(c, null, poubelle, uid);
        }

        public List<HavenBagStore.StoredItem> Sac(long personnage)
        {
            using var c = Ouvrir();
            return Lignes(c, null, "SELECT Uid, Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $a AND Position = $b ORDER BY Uid;",
                          personnage, Equipment.Bag);
        }

        public HavenBagStore.StoredItem? DansLeSac(long personnage, long uid)
        {
            using var c = Ouvrir();
            return DuSac(c, null, personnage, uid);
        }

        /// <summary>Du sac à la poubelle. <paramref name="quantite"/> ≤ 0 ou plus que la pile : toute la pile.</summary>
        public Geste Jeter(int poubelle, long personnage, long uid, int quantite, int places)
        {
            using var c = Ouvrir();
            var vu = DuSac(c, null, personnage, uid);
            if (vu == null) return new Geste(Refus.Absent);
            // Pris avant la transaction : le donneur d'uid et le modèle se lisent par leur propre connexion.
            bool empile = RegroupementPiles.Regrouper(vu.Gid);
            long neuf = UidNeuf();

            using var tx = c.BeginTransaction();
            var o = DuSac(c, tx, personnage, uid);
            if (o == null || o.Gid != vu.Gid) return new Geste(Refus.Absent);
            int n = quantite <= 0 || quantite > o.Quantity ? o.Quantity : quantite;

            var dedans = ContenuDe(c, tx, poubelle);
            var pile = empile
                ? dedans.Find(x => x.Gid == o.Gid && RegroupementPiles.MemesEffets(x.Effects, o.Effects))
                : null;
            if (pile == null && dedans.Count >= places) return new Geste(Refus.Pleine);

            bool entiere = n == o.Quantity;
            long arrive = pile?.Uid
                          ?? (entiere && !DatabaseManager.UidPris(c, uid, sauf: "CharacterItems", tx: tx) ? uid : neuf);

            if (entiere)
                Executer(c, tx, "DELETE FROM CharacterItems WHERE CharacterId = $a AND Uid = $b;", personnage, uid);
            else
                Executer(c, tx, "UPDATE CharacterItems SET Quantity = Quantity - $c WHERE CharacterId = $a AND Uid = $b;", personnage, uid, n);
            if (pile != null)
                Executer(c, tx, $"UPDATE {Table} SET Quantite = Quantite + $c WHERE Element = $a AND Uid = $b;", poubelle, arrive, n);
            else
                Executer(c, tx, $"INSERT INTO {Table} (Element, Uid, Gid, Quantite, Effets) VALUES ($a, $b, $c, $d, $e);",
                         poubelle, arrive, o.Gid, n, o.Effects);
            tx.Commit();

            return new Geste(Refus.Aucun, Copie(arrive, o, n), Copie(arrive, o, (pile?.Quantity ?? 0) + n), o.Quantity - n);
        }

        /// <summary>De la poubelle au sac : sur la pile identique du sac, sinon une ligne neuve.</summary>
        public Geste Reprendre(int poubelle, long personnage, long uid, int quantite)
        {
            using var c = Ouvrir();
            var vu = DeLaPoubelle(c, null, poubelle, uid);
            if (vu == null) return new Geste(Refus.Absent);
            bool empile = RegroupementPiles.Regrouper(vu.Gid);
            long neuf = UidNeuf();

            using var tx = c.BeginTransaction();
            var o = DeLaPoubelle(c, tx, poubelle, uid);
            if (o == null || o.Gid != vu.Gid) return new Geste(Refus.Absent);
            int n = quantite <= 0 || quantite > o.Quantity ? o.Quantity : quantite;
            bool entiere = n == o.Quantity;
            long arrive = entiere && !DatabaseManager.UidPris(c, uid, sauf: Table, tx: tx) ? uid : neuf;

            if (entiere)
                Executer(c, tx, $"DELETE FROM {Table} WHERE Element = $a AND Uid = $b;", poubelle, uid);
            else
                Executer(c, tx, $"UPDATE {Table} SET Quantite = Quantite - $c WHERE Element = $a AND Uid = $b;", poubelle, uid, n);
            var sac = RegroupementPiles.DansLeSac(c, tx, personnage, arrive, o.Gid, n, o.Effects, empile);
            tx.Commit();

            return new Geste(Refus.Aucun, Copie(sac.Uid, o, n), Copie(uid, o, o.Quantity - n), o.Quantity - n, sac);
        }

        private static HavenBagStore.StoredItem Copie(long uid, HavenBagStore.StoredItem modele, int quantite)
            => new() { Uid = uid, Gid = modele.Gid, Quantity = quantite, Effects = modele.Effects };

        private static List<HavenBagStore.StoredItem> ContenuDe(SqliteConnection c, SqliteTransaction? tx, int poubelle)
            => Lignes(c, tx, $"SELECT Uid, Gid, Quantite, Effets FROM {Table} WHERE Element = $a ORDER BY Uid;", poubelle);

        private static HavenBagStore.StoredItem? DuSac(SqliteConnection c, SqliteTransaction? tx, long personnage, long uid)
        {
            var l = Lignes(c, tx, "SELECT Uid, Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $a AND Uid = $b AND Position = $c;",
                           personnage, uid, Equipment.Bag);
            return l.Count > 0 ? l[0] : null;
        }

        private static HavenBagStore.StoredItem? DeLaPoubelle(SqliteConnection c, SqliteTransaction? tx, int poubelle, long uid)
        {
            var l = Lignes(c, tx, $"SELECT Uid, Gid, Quantite, Effets FROM {Table} WHERE Element = $a AND Uid = $b;", poubelle, uid);
            return l.Count > 0 ? l[0] : null;
        }

        private static List<HavenBagStore.StoredItem> Lignes(SqliteConnection c, SqliteTransaction? tx, string sql, params object[] valeurs)
        {
            using var t = Commande(c, tx, sql, valeurs);
            using var r = t.ExecuteReader();
            var sortie = new List<HavenBagStore.StoredItem>();
            while (r.Read())
            {
                sortie.Add(new HavenBagStore.StoredItem
                {
                    Uid = r.GetInt64(0),
                    Gid = r.GetInt32(1),
                    Quantity = r.IsDBNull(2) ? 1 : r.GetInt32(2),
                    Effects = r.IsDBNull(3) ? "" : r.GetString(3),
                });
            }
            return sortie;
        }

        private static void Executer(SqliteConnection c, SqliteTransaction tx, string sql, params object[] valeurs)
        {
            using var t = Commande(c, tx, sql, valeurs);
            if (t.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Poubelle : la ligne attendue n'est plus là, rien n'est écrit.");
        }

        private static SqliteCommand Commande(SqliteConnection c, SqliteTransaction? tx, string sql, object[] valeurs)
        {
            var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = sql;
            for (int i = 0; i < valeurs.Length; i++) t.Parameters.AddWithValue("$" + (char)('a' + i), valeurs[i]);
            return t;
        }
    }
}
