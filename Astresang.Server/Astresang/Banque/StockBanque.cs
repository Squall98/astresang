using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Banque
{
    /// <summary>
    /// Ce que la banque garde, par COMPTE (étape D1b-14) : les objets et les kamas, partagés par tous
    /// les personnages du compte. Deux tables dans la base du monde, à côté de <c>CharacterItems</c> :
    ///
    ///   BanqueObjets (Uid, Compte, Gid, Quantite, Effets)    un objet est ici OU dans un sac, jamais les deux
    ///   BanqueKamas  (Compte, Kamas)
    ///
    /// Un objet déposé garde son uid et ses effets tels qu'en base, lignes cachées comprises (réserve
    /// de puits de la forgemagie, signatures) : il ressort identique. Une pile partagée en deux
    /// donne un uid neuf à la part qui bouge, comme le coffre du havre-sac (D1a-44).
    /// </summary>
    public sealed class StockBanque
    {
        private readonly string _connexion;

        public StockBanque(string connexion) => _connexion = connexion;

        private static StockBanque? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        public static StockBanque Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        /// <summary>Un stock sur cette base, tables créées.</summary>
        public static StockBanque Creer(string connexion)
        {
            var s = new StockBanque(connexion);
            s.CreerTables();
            return s;
        }

        /// <summary>Le donneur d'uid neuf (les tests le remplacent).</summary>
        public Func<long> UidNeuf { get; set; } = DatabaseManager.NextItemUid;

        public sealed record ObjetBanque(long Uid, int Gid, int Quantite, string Effets);

        public void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS BanqueObjets (
                    Uid      INTEGER PRIMARY KEY,
                    Compte   INTEGER NOT NULL,
                    Gid      INTEGER NOT NULL,
                    Quantite INTEGER NOT NULL DEFAULT 1,
                    Effets   TEXT);
                CREATE INDEX IF NOT EXISTS BanqueObjetsCompte ON BanqueObjets (Compte);
                CREATE TABLE IF NOT EXISTS BanqueKamas (
                    Compte INTEGER PRIMARY KEY,
                    Kamas  INTEGER NOT NULL DEFAULT 0);";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        public List<ObjetBanque> Contenu(long compte)
        {
            var sortie = new List<ObjetBanque>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Uid, Gid, Quantite, Effets FROM BanqueObjets WHERE Compte = $c ORDER BY Uid;";
            t.Parameters.AddWithValue("$c", compte);
            using var r = t.ExecuteReader();
            while (r.Read())
                sortie.Add(new ObjetBanque(r.GetInt64(0), r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), r.IsDBNull(3) ? "" : r.GetString(3)));
            return sortie;
        }

        /// <summary>Le sac du personnage (pas ce qu'il porte), lu comme la banque (étape D1b-67 : « tout transférer »).</summary>
        public List<ObjetBanque> Sac(long personnage)
        {
            var sortie = new List<ObjetBanque>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Uid, Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Position = $sac ORDER BY Uid;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            using var r = t.ExecuteReader();
            while (r.Read())
                sortie.Add(new ObjetBanque(r.GetInt64(0), r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), r.IsDBNull(3) ? "" : r.GetString(3)));
            return sortie;
        }

        public ObjetBanque? Objet(long compte, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Gid, Quantite, Effets FROM BanqueObjets WHERE Compte = $c AND Uid = $u;";
            t.Parameters.AddWithValue("$c", compte);
            t.Parameters.AddWithValue("$u", uid);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetBanque(uid, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)) : null;
        }

        /// <summary>Un objet du sac du personnage, lu comme ceux de la banque (null : pas à lui, ou pas dans le sac).</summary>
        public ObjetBanque? DansLeSac(long personnage, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$u", uid);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetBanque(uid, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)) : null;
        }

        /// <summary>
        /// L'uid sous lequel une pile entière arrive : le sien, sauf si un autre objet le porte déjà
        /// ailleurs (uid redonné avant D1b-46, ou base abîmée) ; alors un uid neuf, pour que rien ne
        /// s'écrase ni ne se double. <paramref name="depuis"/> : la table d'où il part.
        /// </summary>
        private long UidLibre(long uid, string depuis)
        {
            using var c = Ouvrir();
            if (!DatabaseManager.UidPris(c, uid, sauf: depuis)) return uid;
            long neuf = UidNeuf();
            Console.WriteLine($"[Banque] Uid {uid} déjà porté par un autre objet : l'objet repart sous l'uid {neuf}.");
            return neuf;
        }

        public long Kamas(long compte)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Kamas FROM BanqueKamas WHERE Compte = $c;";
            t.Parameters.AddWithValue("$c", compte);
            return t.ExecuteScalar() is long k ? k : 0;
        }

        /// <summary>
        /// Du sac à la banque. <paramref name="quantite"/> ≤ 0 ou plus que la pile : toute la pile.
        /// Rend l'uid de ce qui est arrivé à la banque (la pile identique déjà là si <paramref name="regrouper"/>,
        /// neuf si la pile a été partagée), ou 0.
        /// </summary>
        public long Deposer(long compte, long personnage, long uid, int quantite, bool regrouper = true)
        {
            var o = DansLeSac(personnage, uid);
            if (o == null) return 0;
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            bool toute = bouge >= o.Quantite;

            // Une pile identique déjà en banque (même modèle, mêmes effets, lignes cachées comprises) :
            // la part déposée s'y ajoute, comme l'officiel et le coffre de guilde (étape D1b-48 ; avant,
            // 10 puis 5 blés faisaient deux piles). Réglage banque.regrouper_piles.
            long pareil = regrouper ? PileIdentique(compte, o.Gid, o.Effets) : 0;
            // Pris avant la transaction (le donneur d'uid lit la base avec sa propre connexion).
            long arrive = pareil != 0 ? pareil : toute ? UidLibre(uid, depuis: "CharacterItems") : UidNeuf();

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = toute
                    ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $u;"
                    : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $p AND Uid = $u;";
                t.Parameters.AddWithValue("$p", personnage);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$n", bouge);
                if (t.ExecuteNonQuery() != 1) return 0;
            }
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = pareil != 0
                    ? "UPDATE BanqueObjets SET Quantite = Quantite + $n WHERE Compte = $c AND Uid = $u;"
                    : "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) VALUES ($u, $c, $g, $n, $e);";
                t.Parameters.AddWithValue("$u", arrive);
                t.Parameters.AddWithValue("$c", compte);
                t.Parameters.AddWithValue("$g", o.Gid);
                t.Parameters.AddWithValue("$n", bouge);
                t.Parameters.AddWithValue("$e", o.Effets);
                if (t.ExecuteNonQuery() != 1) return 0;
            }
            tx.Commit();
            return arrive;
        }

        /// <summary>L'uid de la première pile de la banque de ce compte avec ce modèle et ces effets (0 : aucune).</summary>
        public long PileIdentique(long compte, int gid, string? effets)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Uid FROM BanqueObjets WHERE Compte = $c AND Gid = $g AND IFNULL(Effets, '') = $e ORDER BY Uid LIMIT 1;";
            t.Parameters.AddWithValue("$c", compte);
            t.Parameters.AddWithValue("$g", gid);
            t.Parameters.AddWithValue("$e", effets ?? "");
            return t.ExecuteScalar() is long u ? u : 0;
        }

        /// <summary>De la banque au sac de ce personnage. Rend l'uid arrivé dans le sac, ou 0.</summary>
        public long Retirer(long compte, long personnage, long uid, int quantite)
            => Retirer(compte, personnage, uid, quantite, regrouper: false)?.Uid ?? 0;

        /// <summary>
        /// De la banque au sac. Avec <paramref name="regrouper"/>, la part retirée rejoint la pile identique du
        /// sac (même modèle, mêmes effets ; étape D1b-99 : avant, une pile neuve à chaque retrait), sinon une
        /// ligne neuve. Rend ce qui est arrivé (uid, total de la pile, regroupé ou non), ou null.
        /// </summary>
        public Objets.RegroupementPiles.Arrivee? Retirer(long compte, long personnage, long uid, int quantite, bool regrouper)
        {
            var o = Objet(compte, uid);
            if (o == null) return null;
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            regrouper = regrouper && Objets.RegroupementPiles.Regrouper(o.Gid);
            // Pris avant la transaction (le donneur d'uid lit la base avec sa propre connexion) ; ne sert pas si
            // la part rejoint une pile du sac.
            long arrive = bouge >= o.Quantite ? UidLibre(uid, depuis: "BanqueObjets") : UidNeuf();

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = bouge >= o.Quantite
                    ? "DELETE FROM BanqueObjets WHERE Compte = $c AND Uid = $u;"
                    : "UPDATE BanqueObjets SET Quantite = Quantite - $n WHERE Compte = $c AND Uid = $u;";
                t.Parameters.AddWithValue("$c", compte);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$n", bouge);
                if (t.ExecuteNonQuery() != 1) return null;
            }
            var a = Objets.RegroupementPiles.DansLeSac(c, tx, personnage, arrive, o.Gid, bouge, o.Effets, regrouper);
            tx.Commit();
            return a;
        }

        /// <summary>
        /// Le prix d'ouverture : pris d'abord dans le sac, puis dans la banque (comme l'officiel). Rend
        /// (kamas du personnage, kamas de la banque) après, ou null si les deux ensemble ne suffisent pas.
        /// </summary>
        public (long Personnage, long Banque)? Payer(long compte, long personnage, long kamasPersonnage, long prix)
        {
            long banque = Kamas(compte);
            if (prix <= 0) return (kamasPersonnage, banque);
            if (kamasPersonnage + banque < prix) return null;
            long duSac = Math.Min(kamasPersonnage, prix);
            long perso = kamasPersonnage - duSac;
            banque -= prix - duSac;
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "UPDATE Characters SET Kamas = $k WHERE Id = $p;";
                t.Parameters.AddWithValue("$k", perso);
                t.Parameters.AddWithValue("$p", personnage);
                t.ExecuteNonQuery();
            }
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "INSERT INTO BanqueKamas (Compte, Kamas) VALUES ($c, $k) ON CONFLICT(Compte) DO UPDATE SET Kamas = $k;";
                t.Parameters.AddWithValue("$c", compte);
                t.Parameters.AddWithValue("$k", banque);
                t.ExecuteNonQuery();
            }
            tx.Commit();
            return (perso, banque);
        }

        /// <summary>
        /// Des kamas entre le personnage et la banque : positif = déposer, négatif = retirer. Rend
        /// (kamas du personnage, kamas de la banque) après, ou null si celui qui donne n'en a pas assez.
        /// <paramref name="kamasPersonnage"/> : ses kamas en session, réécrits en base avec la banque.
        /// Les deux lignes changent ensemble (une transaction) : aucun kama ne se crée ni ne se perd.
        /// </summary>
        public (long Personnage, long Banque)? BougerKamas(long compte, long personnage, long kamasPersonnage, long montant)
        {
            if (montant == 0) return null;
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            // Les kamas du personnage sont ceux de sa session (la base peut avoir du retard).
            long perso = kamasPersonnage, banque;
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "SELECT Kamas FROM BanqueKamas WHERE Compte = $c;";
                t.Parameters.AddWithValue("$c", compte);
                banque = t.ExecuteScalar() is long b ? b : 0;
            }
            if (montant > 0 && montant > perso) return null;
            if (montant > 0 && banque > long.MaxValue - montant) return null;   // la banque ne déborde pas (durcissement D1b-141)
            // Sans « -montant » : long.MinValue est son propre opposé et passait le contrôle (étape D1b-129).
            if (montant < 0 && montant < -Math.Max(0, banque)) return null;
            if (montant < 0 && perso > long.MaxValue + montant) return null;   // le sac ne déborde pas non plus
            perso -= montant;
            banque += montant;
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "UPDATE Characters SET Kamas = $k WHERE Id = $p;";
                t.Parameters.AddWithValue("$k", perso);
                t.Parameters.AddWithValue("$p", personnage);
                t.ExecuteNonQuery();
            }
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "INSERT INTO BanqueKamas (Compte, Kamas) VALUES ($c, $k) ON CONFLICT(Compte) DO UPDATE SET Kamas = $k;";
                t.Parameters.AddWithValue("$c", compte);
                t.Parameters.AddWithValue("$k", banque);
                t.ExecuteNonQuery();
            }
            tx.Commit();
            return (perso, banque);
        }
    }
}
