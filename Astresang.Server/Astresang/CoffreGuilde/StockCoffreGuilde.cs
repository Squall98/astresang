using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Ce que garde le coffre d'une guilde (étape D1b-17), dans la base du monde :
    ///
    ///   CoffreGuildeObjets  (Uid, Guilde, Onglet, Gid, Quantite, Effets)   un objet est ici OU dans un sac
    ///   CoffreGuildeOnglets (Guilde, Onglet, Nom, Picto)                   le nom et l'icône choisis
    ///   CoffreGuildeJournal (Id, Guilde, Onglet, Quand, Personnage, Nom, Gid, Quantite, Sens)
    ///
    /// Comme la banque : un objet déposé garde son uid et sa chaîne d'effets (lignes cachées
    /// comprises) ; une part de pile prend un uid neuf. Un objet identique (même modèle, mêmes
    /// effets) déjà dans l'onglet reçoit la quantité déposée au lieu de prendre une case de plus
    /// (100 cases par onglet, comme l'officiel). Chaque geste est une transaction SQLite : deux
    /// membres qui prennent le même objet en même temps, un seul l'a.
    /// </summary>
    public sealed class StockCoffreGuilde
    {
        public const string TableObjets = "CoffreGuildeObjets";

        /// <summary>Le donneur d'uid regarde aussi ce coffre (D1b-46), dès le chargement du serveur.</summary>
        [ModuleInitializer]
        internal static void InscrireLaTable() => DatabaseManager.InscrireTableDObjets(TableObjets);

        private readonly string _connexion;

        public StockCoffreGuilde(string connexion) => _connexion = connexion;

        private static StockCoffreGuilde? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        public static StockCoffreGuilde Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        public static StockCoffreGuilde Creer(string connexion)
        {
            var s = new StockCoffreGuilde(connexion);
            s.CreerTables();
            return s;
        }

        /// <summary>Le donneur d'uid neuf (les tests le remplacent).</summary>
        public Func<long> UidNeuf { get; set; } = DatabaseManager.NextItemUid;

        /// <summary>L'heure des lignes du journal (les tests la fixent).</summary>
        public Func<DateTimeOffset> Maintenant { get; set; } = () => DateTimeOffset.UtcNow;

        public sealed record ObjetCoffre(long Uid, int Onglet, int Gid, int Quantite, string Effets);
        public sealed record Onglet(int Numero, string Nom, int Picto, IReadOnlyList<int> Types)
        {
            public Onglet(int numero, string nom, int picto) : this(numero, nom, picto, Array.Empty<int>()) { }
        }
        /// <param name="Vers">L'onglet d'arrivée d'un objet déplacé d'un onglet à l'autre (0 : dépôt ou retrait).</param>
        public sealed record LigneJournal(long Id, int Onglet, DateTimeOffset Quand, long Personnage, string Nom, int Gid, int Quantite, bool Depot, int Vers = 0);

        /// <summary>Ce qui a bougé : l'uid arrivé, et s'il a rejoint une pile déjà là (coffre) .</summary>
        public readonly record struct Mouvement(long Arrive, bool Fusionne, int Quantite)
        {
            public bool Fait => Arrive != 0;
        }

        public enum Refus { Aucun, Absent, Plein }

        public void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS CoffreGuildeObjets (
                    Uid      INTEGER PRIMARY KEY,
                    Guilde   INTEGER NOT NULL,
                    Onglet   INTEGER NOT NULL,
                    Gid      INTEGER NOT NULL,
                    Quantite INTEGER NOT NULL DEFAULT 1,
                    Effets   TEXT);
                CREATE INDEX IF NOT EXISTS CoffreGuildeObjetsOnglet ON CoffreGuildeObjets (Guilde, Onglet);
                CREATE TABLE IF NOT EXISTS CoffreGuildeOnglets (
                    Guilde INTEGER NOT NULL,
                    Onglet INTEGER NOT NULL,
                    Nom    TEXT NOT NULL DEFAULT '',
                    Picto  INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Guilde, Onglet));
                CREATE TABLE IF NOT EXISTS CoffreGuildeJournal (
                    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    Guilde     INTEGER NOT NULL,
                    Onglet     INTEGER NOT NULL,
                    Quand      INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL,
                    Nom        TEXT NOT NULL DEFAULT '',
                    Gid        INTEGER NOT NULL,
                    Quantite   INTEGER NOT NULL,
                    Sens       INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS CoffreGuildeJournalGuilde ON CoffreGuildeJournal (Guilde, Id);";
            t.ExecuteNonQuery();
            // Étape D1b-122 : un déplacement d'onglet à onglet est au journal aussi, avec son arrivée.
            using (var vers = c.CreateCommand())
            {
                vers.CommandText = "SELECT COUNT(*) FROM pragma_table_info('CoffreGuildeJournal') WHERE name = 'Vers';";
                if (Convert.ToInt32(vers.ExecuteScalar()) == 0)
                {
                    vers.CommandText = "ALTER TABLE CoffreGuildeJournal ADD COLUMN Vers INTEGER NOT NULL DEFAULT 0;";
                    vers.ExecuteNonQuery();
                }
            }
            // Étape D1b-73 : les types d'objets acceptés par un onglet (« 12,16 » ; vide : tous).
            using var lire = c.CreateCommand();
            lire.CommandText = "SELECT COUNT(*) FROM pragma_table_info('CoffreGuildeOnglets') WHERE name = 'Types';";
            if (Convert.ToInt32(lire.ExecuteScalar()) == 0)
            {
                using var ajout = c.CreateCommand();
                ajout.CommandText = "ALTER TABLE CoffreGuildeOnglets ADD COLUMN Types TEXT NOT NULL DEFAULT '';";
                ajout.ExecuteNonQuery();
            }
        }

        /// <summary>« 12,16 » → [12, 16] (le reste est ignoré).</summary>
        internal static List<int> LireTypes(string? texte)
            => (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out int n) ? n : 0).Where(n => n > 0).Distinct().OrderBy(n => n).ToList();

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            // Deux retraits en même temps : attendre le verrou au lieu d'échouer (« database is locked »).
            using (var p = c.CreateCommand()) { p.CommandText = "PRAGMA busy_timeout=5000;"; p.ExecuteNonQuery(); }
            return c;
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────────

        public List<ObjetCoffre> Contenu(long guilde, int onglet)
        {
            var sortie = new List<ObjetCoffre>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Uid, Gid, Quantite, Effets FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o ORDER BY Uid;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$o", onglet);
            using var r = t.ExecuteReader();
            while (r.Read())
                sortie.Add(new ObjetCoffre(r.GetInt64(0), onglet, r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), r.IsDBNull(3) ? "" : r.GetString(3)));
            return sortie;
        }

        public ObjetCoffre? Objet(long guilde, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Onglet, Gid, Quantite, Effets FROM CoffreGuildeObjets WHERE Guilde = $g AND Uid = $u;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$u", uid);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetCoffre(uid, r.GetInt32(0), r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), r.IsDBNull(3) ? "" : r.GetString(3)) : null;
        }

        public int Cases(long guilde, int onglet)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT COUNT(*) FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$o", onglet);
            return Convert.ToInt32(t.ExecuteScalar());
        }

        /// <summary>Un objet du sac du personnage (null : pas à lui, ou pas dans le sac).</summary>
        public ObjetCoffre? DansLeSac(long personnage, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$u", uid);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetCoffre(uid, 0, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)) : null;
        }

        /// <summary>Les onglets nommés par la guilde (les autres gardent le nom du jeu).</summary>
        public Dictionary<int, Onglet> Onglets(long guilde)
        {
            var sortie = new Dictionary<int, Onglet>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Onglet, Nom, Picto, Types FROM CoffreGuildeOnglets WHERE Guilde = $g;";
            t.Parameters.AddWithValue("$g", guilde);
            using var r = t.ExecuteReader();
            while (r.Read()) sortie[r.GetInt32(0)] = new Onglet(r.GetInt32(0), r.GetString(1), r.GetInt32(2), LireTypes(r.IsDBNull(3) ? "" : r.GetString(3)));
            return sortie;
        }

        public void NommerOnglet(long guilde, int onglet, string nom, int picto, IEnumerable<int>? types = null)
        {
            string permis = string.Join(",", (types ?? Array.Empty<int>()).Where(n => n > 0).Distinct().OrderBy(n => n));
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"INSERT INTO CoffreGuildeOnglets (Guilde, Onglet, Nom, Picto, Types) VALUES ($g, $o, $n, $p, $t)
                              ON CONFLICT(Guilde, Onglet) DO UPDATE SET Nom = $n, Picto = $p, Types = $t;";
            t.Parameters.AddWithValue("$t", permis);
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$o", onglet);
            t.Parameters.AddWithValue("$n", nom ?? "");
            t.Parameters.AddWithValue("$p", picto);
            t.ExecuteNonQuery();
        }

        /// <summary>Les dernières lignes du journal du coffre (les plus récentes d'abord).</summary>
        public List<LigneJournal> Journal(long guilde, int combien = 50)
        {
            var sortie = new List<LigneJournal>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Id, Onglet, Quand, Personnage, Nom, Gid, Quantite, Sens, Vers FROM CoffreGuildeJournal WHERE Guilde = $g ORDER BY Id DESC LIMIT $n;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$n", combien);
            using var r = t.ExecuteReader();
            while (r.Read())
                sortie.Add(new LigneJournal(r.GetInt64(0), r.GetInt32(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
                    r.GetInt64(3), r.GetString(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7) == 1, r.GetInt32(8)));
            return sortie;
        }

        // ─── Bouger ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// L'uid sous lequel une pile entière arrive : le sien, sauf si un autre objet le porte déjà
        /// ailleurs ; alors un uid neuf (comme la banque, D1b-46).
        /// </summary>
        private long UidLibre(long uid, string depuis)
        {
            using (var c = Ouvrir())
                if (!DatabaseManager.UidPris(c, uid, sauf: depuis)) return uid;
            long neuf = UidNeuf();
            Console.WriteLine($"[Coffre de guilde] Uid {uid} déjà porté par un autre objet : l'objet repart sous l'uid {neuf}.");
            return neuf;
        }

        /// <summary>
        /// Du sac à un onglet. <paramref name="quantite"/> ≤ 0 ou plus que la pile : toute la pile.
        /// Un objet identique déjà dans l'onglet reçoit la quantité ; sinon il faut une case libre.
        /// </summary>
        public (Mouvement Mouvement, Refus Refus) Deposer(long guilde, int onglet, long personnage, string nom, long uid, int quantite, int casesMax)
        {
            var o = DansLeSac(personnage, uid);
            if (o == null) return (default, Refus.Absent);
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            bool toute = bouge >= o.Quantite;
            // Pris avant la transaction (le donneur d'uid lit la base avec sa propre connexion).
            long candidat = toute ? UidLibre(uid, depuis: "CharacterItems") : UidNeuf();

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            long pareil = 0;
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "SELECT Uid FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o AND Gid = $gid AND IFNULL(Effets, '') = $e ORDER BY Uid LIMIT 1;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$o", onglet);
                t.Parameters.AddWithValue("$gid", o.Gid);
                t.Parameters.AddWithValue("$e", o.Effets ?? "");
                if (t.ExecuteScalar() is long u) pareil = u;
            }
            if (pareil == 0)
            {
                using var t = c.CreateCommand();
                t.Transaction = tx;
                t.CommandText = "SELECT COUNT(*) FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$o", onglet);
                if (Convert.ToInt32(t.ExecuteScalar()) >= casesMax) return (default, Refus.Plein);
            }

            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = toute
                    ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;"
                    : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $p AND Uid = $u AND Position = $sac AND Quantity > $n;";
                t.Parameters.AddWithValue("$p", personnage);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$n", bouge);
                t.Parameters.AddWithValue("$sac", Equipment.Bag);
                if (t.ExecuteNonQuery() != 1) return (default, Refus.Absent);
            }

            long arrive;
            if (pareil != 0)
            {
                arrive = pareil;
                using var t = c.CreateCommand();
                t.Transaction = tx;
                t.CommandText = "UPDATE CoffreGuildeObjets SET Quantite = Quantite + $n WHERE Uid = $u;";
                t.Parameters.AddWithValue("$n", bouge);
                t.Parameters.AddWithValue("$u", pareil);
                t.ExecuteNonQuery();
            }
            else
            {
                arrive = candidat;
                using var t = c.CreateCommand();
                t.Transaction = tx;
                t.CommandText = "INSERT INTO CoffreGuildeObjets (Uid, Guilde, Onglet, Gid, Quantite, Effets) VALUES ($u, $g, $o, $gid, $n, $e);";
                t.Parameters.AddWithValue("$u", arrive);
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$o", onglet);
                t.Parameters.AddWithValue("$gid", o.Gid);
                t.Parameters.AddWithValue("$n", bouge);
                t.Parameters.AddWithValue("$e", o.Effets ?? "");
                t.ExecuteNonQuery();
            }
            Noter(c, tx, guilde, onglet, personnage, nom, o.Gid, bouge, depot: true);
            tx.Commit();
            return (new Mouvement(arrive, pareil != 0, bouge), Refus.Aucun);
        }

        /// <summary>D'un onglet au sac de ce personnage (toujours une ligne neuve). Rend l'uid arrivé dans le sac.</summary>
        public (Mouvement Mouvement, Refus Refus) Retirer(long guilde, int onglet, long personnage, string nom, long uid, int quantite)
        {
            var (m, refus, _) = Retirer(guilde, onglet, personnage, nom, uid, quantite, regrouper: false);
            return (m, refus);
        }

        /// <summary>
        /// D'un onglet au sac. Avec <paramref name="regrouper"/>, la part retirée rejoint la pile identique du sac
        /// (même modèle, mêmes effets ; suite de D1b-99 : avant, une pile neuve à chaque retrait, comme la banque
        /// avant D1b-99), sinon une ligne neuve. <c>Sac</c> : ce qui est arrivé (uid, total de la pile, regroupé ou non).
        /// </summary>
        public (Mouvement Mouvement, Refus Refus, Objets.RegroupementPiles.Arrivee? Sac) Retirer(long guilde, int onglet, long personnage,
                                                                                                string nom, long uid, int quantite, bool regrouper)
        {
            var o = Objet(guilde, uid);
            if (o == null || o.Onglet != onglet) return (default, Refus.Absent, null);
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            bool toute = bouge >= o.Quantite;
            regrouper = regrouper && Objets.RegroupementPiles.Regrouper(o.Gid);
            // Pris avant la transaction (le donneur d'uid lit la base avec sa propre connexion) ; ne sert pas si
            // la part rejoint une pile du sac.
            long arrive = toute ? UidLibre(uid, depuis: TableObjets) : UidNeuf();

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                // La quantité lue est remise dans la condition : si un autre membre a pris entre-temps, rien ne bouge.
                t.CommandText = toute
                    ? "DELETE FROM CoffreGuildeObjets WHERE Guilde = $g AND Uid = $u AND Onglet = $o AND Quantite = $q;"
                    : "UPDATE CoffreGuildeObjets SET Quantite = Quantite - $n WHERE Guilde = $g AND Uid = $u AND Onglet = $o AND Quantite = $q;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$o", onglet);
                t.Parameters.AddWithValue("$q", o.Quantite);
                t.Parameters.AddWithValue("$n", bouge);
                if (t.ExecuteNonQuery() != 1) return (default, Refus.Absent, null);
            }
            var a = Objets.RegroupementPiles.DansLeSac(c, tx, personnage, arrive, o.Gid, bouge, o.Effets ?? "", regrouper);
            Noter(c, tx, guilde, onglet, personnage, nom, o.Gid, bouge, depot: false);
            tx.Commit();
            return (new Mouvement(a.Uid, false, bouge), Refus.Aucun, a);
        }

        /// <summary>
        /// D'un onglet à un autre de la même guilde (la pile entière ou une part). Rend l'uid arrivé
        /// dans l'onglet de destination.
        /// </summary>
        public (Mouvement Mouvement, Refus Refus) Transferer(long guilde, int de, int vers, long uid, int quantite, int casesMax,
                                                             long personnage = 0, string nom = "")
        {
            var o = Objet(guilde, uid);
            if (o == null || o.Onglet != de || de == vers) return (default, Refus.Absent);
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            bool toute = bouge >= o.Quantite;
            long neuf = toute ? 0 : UidNeuf();

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            long pareil = 0;
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "SELECT Uid FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o AND Gid = $gid AND IFNULL(Effets, '') = $e ORDER BY Uid LIMIT 1;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$o", vers);
                t.Parameters.AddWithValue("$gid", o.Gid);
                t.Parameters.AddWithValue("$e", o.Effets ?? "");
                if (t.ExecuteScalar() is long u) pareil = u;
            }
            if (pareil == 0)
            {
                using var t = c.CreateCommand();
                t.Transaction = tx;
                t.CommandText = "SELECT COUNT(*) FROM CoffreGuildeObjets WHERE Guilde = $g AND Onglet = $o;";
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$o", vers);
                if (Convert.ToInt32(t.ExecuteScalar()) >= casesMax) return (default, Refus.Plein);
            }
            long arrive;
            if (toute && pareil == 0)
            {
                // La pile entière change seulement d'onglet : même ligne, même uid.
                using var t = c.CreateCommand();
                t.Transaction = tx;
                t.CommandText = "UPDATE CoffreGuildeObjets SET Onglet = $vers WHERE Guilde = $g AND Uid = $u AND Onglet = $de AND Quantite = $q;";
                t.Parameters.AddWithValue("$vers", vers);
                t.Parameters.AddWithValue("$g", guilde);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$de", de);
                t.Parameters.AddWithValue("$q", o.Quantite);
                if (t.ExecuteNonQuery() != 1) return (default, Refus.Absent);
                arrive = uid;
            }
            else
            {
                using (var t = c.CreateCommand())
                {
                    t.Transaction = tx;
                    t.CommandText = toute
                        ? "DELETE FROM CoffreGuildeObjets WHERE Guilde = $g AND Uid = $u AND Onglet = $de AND Quantite = $q;"
                        : "UPDATE CoffreGuildeObjets SET Quantite = Quantite - $n WHERE Guilde = $g AND Uid = $u AND Onglet = $de AND Quantite = $q;";
                    t.Parameters.AddWithValue("$g", guilde);
                    t.Parameters.AddWithValue("$u", uid);
                    t.Parameters.AddWithValue("$de", de);
                    t.Parameters.AddWithValue("$q", o.Quantite);
                    t.Parameters.AddWithValue("$n", bouge);
                    if (t.ExecuteNonQuery() != 1) return (default, Refus.Absent);
                }
                using (var t = c.CreateCommand())
                {
                    t.Transaction = tx;
                    if (pareil != 0)
                    {
                        arrive = pareil;
                        t.CommandText = "UPDATE CoffreGuildeObjets SET Quantite = Quantite + $n WHERE Uid = $u;";
                        t.Parameters.AddWithValue("$u", pareil);
                    }
                    else
                    {
                        arrive = neuf;
                        t.CommandText = "INSERT INTO CoffreGuildeObjets (Uid, Guilde, Onglet, Gid, Quantite, Effets) VALUES ($u, $g, $o, $gid, $n, $e);";
                        t.Parameters.AddWithValue("$u", arrive);
                        t.Parameters.AddWithValue("$g", guilde);
                        t.Parameters.AddWithValue("$o", vers);
                        t.Parameters.AddWithValue("$gid", o.Gid);
                        t.Parameters.AddWithValue("$e", o.Effets ?? "");
                    }
                    t.Parameters.AddWithValue("$n", bouge);
                    t.ExecuteNonQuery();
                }
            }
            if (personnage != 0) Noter(c, tx, guilde, de, personnage, nom, o.Gid, bouge, depot: false, vers: vers);
            tx.Commit();
            return (new Mouvement(arrive, pareil != 0, bouge), Refus.Aucun);
        }

        private void Noter(SqliteConnection c, SqliteTransaction tx, long guilde, int onglet, long personnage, string nom, int gid, int quantite, bool depot, int vers = 0)
        {
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = @"INSERT INTO CoffreGuildeJournal (Guilde, Onglet, Quand, Personnage, Nom, Gid, Quantite, Sens, Vers)
                              VALUES ($g, $o, $q, $p, $n, $gid, $qt, $s, $vers);";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$o", onglet);
            t.Parameters.AddWithValue("$q", Maintenant().ToUnixTimeMilliseconds());
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$n", nom ?? "");
            t.Parameters.AddWithValue("$gid", gid);
            t.Parameters.AddWithValue("$qt", quantite);
            t.Parameters.AddWithValue("$s", depot ? 1 : 0);
            t.Parameters.AddWithValue("$vers", vers);
            t.ExecuteNonQuery();
        }
    }
}
