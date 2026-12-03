using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Astresang.Server.Securite;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Maisons
{
    /// <summary>
    /// Ce que les maisons gardent (étape D1b-37), dans la base du monde :
    ///
    ///   Maisons            (Instance, Carte, Element, Compte, Personnage, NomProprio, Pseudo, Prix, Code, Guilde, DroitsGuilde, AcheteLe)
    ///   MaisonCoffreObjets (Uid, Instance, Gid, Quantite, Effets)   un objet est ici OU dans un sac, jamais les deux
    ///
    /// Une maison = une porte (carte, élément). Sa ligne naît la première fois qu'on la touche ; son
    /// numéro (<c>Instance</c>, auto-incrémenté) est celui que voit le client et ne change plus. Une
    /// maison appartient à un COMPTE (comme l'officiel) ; <c>Personnage</c> et <c>NomProprio</c> disent
    /// qui l'a achetée. <c>Prix</c> &gt; 0 : en vente à ce prix.
    /// </summary>
    public sealed class StockMaisons
    {
        public const string TableCoffre = "MaisonCoffreObjets";

        /// <summary>Le donneur d'uid regarde aussi ce coffre (D1b-46), dès le chargement du serveur.</summary>
        [ModuleInitializer]
        internal static void InscrireLaTable() => DatabaseManager.InscrireTableDObjets(TableCoffre);

        private readonly string _connexion;

        private const string FormatCode = "hmac-sha256-v1$";
        private readonly Lazy<byte[]> _cleCode;

        public StockMaisons(string connexion) : this(connexion, null) { }

        private StockMaisons(string connexion, byte[]? cleCode)
        {
            _connexion = connexion;
            _cleCode = new Lazy<byte[]>(() => cleCode ?? HKDF.DeriveKey(HashAlgorithmName.SHA256,
                Convert.FromBase64String(Secrets.Exiger(Secrets.Poivre)), 32, info: "astresang codes maisons"u8.ToArray()));
        }

        private static StockMaisons? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        public static StockMaisons Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        public static StockMaisons Creer(string connexion) => Creer(connexion, null);

        internal static StockMaisons Creer(string connexion, byte[]? cleCode)
        {
            var s = new StockMaisons(connexion, cleCode);
            s.CreerTables();
            return s;
        }

        /// <summary>Le donneur d'uid neuf (les tests le remplacent).</summary>
        public Func<long> UidNeuf { get; set; } = DatabaseManager.NextItemUid;

        public sealed record Maison(int Instance, long Carte, int Element, long Compte, long Personnage, string NomProprio,
                                    string Pseudo, long Prix, string Code, long Guilde, int DroitsGuilde)
        {
            public bool Libre => Compte <= 0;
            public bool EnVente => Prix > 0;
            public bool AvecCode => !string.IsNullOrEmpty(Code);
        }

        public sealed record ObjetCoffre(long Uid, int Gid, int Quantite, string Effets);

        public void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            // BanqueKamas et BanqueObjets : celles de la banque (D1b-14), même forme ; l'argent d'une
            // maison vendue et le coffre d'une maison revendue y vont (rien ne se perd).
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS Maisons (
                    Instance     INTEGER PRIMARY KEY AUTOINCREMENT,
                    Carte        INTEGER NOT NULL,
                    Element      INTEGER NOT NULL,
                    Compte       INTEGER NOT NULL DEFAULT 0,
                    Personnage   INTEGER NOT NULL DEFAULT 0,
                    NomProprio   TEXT NOT NULL DEFAULT '',
                    Pseudo       TEXT NOT NULL DEFAULT '',
                    Prix         INTEGER NOT NULL DEFAULT 0,
                    Code         TEXT NOT NULL DEFAULT '',
                    Guilde       INTEGER NOT NULL DEFAULT 0,
                    DroitsGuilde INTEGER NOT NULL DEFAULT 0,
                    AcheteLe     TEXT,
                    UNIQUE (Carte, Element));
                CREATE TABLE IF NOT EXISTS MaisonCoffreObjets (
                    Uid      INTEGER PRIMARY KEY,
                    Instance INTEGER NOT NULL,
                    Gid      INTEGER NOT NULL,
                    Quantite INTEGER NOT NULL DEFAULT 1,
                    Effets   TEXT);
                CREATE INDEX IF NOT EXISTS MaisonCoffreInstance ON MaisonCoffreObjets (Instance);
                CREATE TABLE IF NOT EXISTS BanqueObjets (
                    Uid      INTEGER PRIMARY KEY,
                    Compte   INTEGER NOT NULL,
                    Gid      INTEGER NOT NULL,
                    Quantite INTEGER NOT NULL DEFAULT 1,
                    Effets   TEXT);
                CREATE TABLE IF NOT EXISTS BanqueKamas (
                    Compte INTEGER PRIMARY KEY,
                    Kamas  INTEGER NOT NULL DEFAULT 0);";
            t.ExecuteNonQuery();
            MigrerCodes(c);
        }

        private void MigrerCodes(SqliteConnection connexion)
        {
            Exec(connexion, null, "PRAGMA secure_delete = ON;");
            using var tx = connexion.BeginTransaction();
            var anciens = new List<(int Instance, string Code)>();
            using (var q = connexion.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT Instance, Code FROM Maisons WHERE Code <> '' AND substr(Code, 1, $n) <> $format;";
                q.Parameters.AddWithValue("$n", FormatCode.Length);
                q.Parameters.AddWithValue("$format", FormatCode);
                using var lecteur = q.ExecuteReader();
                while (lecteur.Read()) anciens.Add((lecteur.GetInt32(0), lecteur.GetString(1)));
            }

            foreach (var (instance, code) in anciens)
                Exec(connexion, tx, "UPDATE Maisons SET Code = $code WHERE Instance = $i;",
                    ("$i", instance), ("$code", HacherCode(instance, code)));
            tx.Commit();
        }

        private string HacherCode(int instance, string code)
        {
            string sel = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            return FormatCode + sel + "$" + Convert.ToHexString(EmpreinteCode(instance, sel, code));
        }

        private byte[] EmpreinteCode(int instance, string sel, string code)
        {
            byte[] entree = Encoding.UTF8.GetBytes(FormattableString.Invariant($"{instance}:{sel}:{code}"));
            try { return HMACSHA256.HashData(_cleCode.Value, entree); }
            finally { CryptographicOperations.ZeroMemory(entree); }
        }

        internal bool VerifierCode(Maison maison, string? code)
        {
            code = (code ?? "").Trim();
            if (code.Length == 0 || !maison.Code.StartsWith(FormatCode, StringComparison.Ordinal)) return false;

            string[] morceaux = maison.Code[FormatCode.Length..].Split('$');
            if (morceaux.Length != 2 || morceaux[0].Length != 32 || morceaux[1].Length != 64) return false;
            string calcule = Convert.ToHexString(EmpreinteCode(maison.Instance, morceaux[0], code));
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(calcule), Encoding.ASCII.GetBytes(morceaux[1]));
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        private const string Colonnes = "Instance, Carte, Element, Compte, Personnage, NomProprio, Pseudo, Prix, Code, Guilde, DroitsGuilde";

        private static Maison Lire(SqliteDataReader r) => new(
            r.GetInt32(0), r.GetInt64(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4), r.GetString(5), r.GetString(6),
            r.GetInt64(7), r.GetString(8), r.GetInt64(9), r.GetInt32(10));

        /// <summary>La maison derrière cette porte ; sa ligne est créée (libre) la première fois.</summary>
        public Maison Obtenir(long carte, int element)
        {
            using var c = Ouvrir();
            using (var t = c.CreateCommand())
            {
                t.CommandText = "INSERT OR IGNORE INTO Maisons (Carte, Element) VALUES ($c, $e);";
                t.Parameters.AddWithValue("$c", carte);
                t.Parameters.AddWithValue("$e", element);
                t.ExecuteNonQuery();
            }
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Maisons WHERE Carte = $c AND Element = $e;";
            q.Parameters.AddWithValue("$c", carte);
            q.Parameters.AddWithValue("$e", element);
            using var r = q.ExecuteReader();
            r.Read();
            return Lire(r);
        }

        /// <summary>
        /// Les maisons de ces portes d'une même carte, dans l'ordre des éléments donnés ; les lignes qui
        /// manquent sont créées (libres) d'un coup, sur une seule connexion (le jss de chaque carte en a besoin).
        /// </summary>
        public List<Maison> DeLaCarte(long carte, IReadOnlyList<int> elements)
        {
            var sortie = new List<Maison>();
            if (elements.Count == 0) return sortie;
            using var c = Ouvrir();
            using (var tx = c.BeginTransaction())
            {
                foreach (int e in elements)
                    Exec(c, tx, "INSERT OR IGNORE INTO Maisons (Carte, Element) VALUES ($c, $e);", ("$c", carte), ("$e", e));
                tx.Commit();
            }
            var parElement = new Dictionary<int, Maison>();
            using (var q = c.CreateCommand())
            {
                q.CommandText = $"SELECT {Colonnes} FROM Maisons WHERE Carte = $c;";
                q.Parameters.AddWithValue("$c", carte);
                using var r = q.ExecuteReader();
                while (r.Read()) { var m = Lire(r); parElement[m.Element] = m; }
            }
            foreach (int e in elements)
                if (parElement.TryGetValue(e, out var m)) sortie.Add(m);
            return sortie;
        }

        public Maison? ParInstance(int instance)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Maisons WHERE Instance = $i;";
            q.Parameters.AddWithValue("$i", instance);
            using var r = q.ExecuteReader();
            return r.Read() ? Lire(r) : null;
        }

        /// <summary>Les maisons de ce compte.</summary>
        public List<Maison> DuCompte(long compte)
        {
            var sortie = new List<Maison>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Maisons WHERE Compte = $c ORDER BY Instance;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            while (r.Read()) sortie.Add(Lire(r));
            return sortie;
        }

        /// <summary>Les maisons partagées avec cette guilde (onglet Maisons de la fenêtre de guilde, D1b-221).</summary>
        public List<Maison> DeLaGuilde(long guilde)
        {
            var sortie = new List<Maison>();
            if (guilde <= 0) return sortie;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Maisons WHERE Guilde = $g AND Compte > 0 ORDER BY Instance;";
            q.Parameters.AddWithValue("$g", guilde);
            using var r = q.ExecuteReader();
            while (r.Read()) sortie.Add(Lire(r));
            return sortie;
        }

        public enum Achat { Fait, PasAVendre, PrixChange, PasAssez, DejaAVous, Introuvable }

        public sealed record ResultatAchat(Achat Issue, long Prix = 0, long KamasApres = 0, long Vendeur = 0, int ObjetsRendus = 0);

        /// <summary>
        /// L'achat, en une transaction : le prix est relu ici (libre : <paramref name="prixDonnees"/> ;
        /// sinon le prix de vente du propriétaire), il doit être celui que le joueur a vu
        /// (<paramref name="prixVu"/>). L'acheteur paie de ses kamas (ceux de sa session,
        /// <paramref name="kamas"/>), l'argent va à la banque du vendeur, le coffre du vendeur aussi ;
        /// la maison change de compte, sans code, sans prix ni partage de guilde.
        /// </summary>
        public ResultatAchat Acheter(int instance, long compte, long personnage, string nom, string pseudo,
                                     long kamas, long prixVu, long prixDonnees)
        {
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            Maison? m;
            using (var q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = $"SELECT {Colonnes} FROM Maisons WHERE Instance = $i;";
                q.Parameters.AddWithValue("$i", instance);
                using var r = q.ExecuteReader();
                m = r.Read() ? Lire(r) : null;
            }
            if (m == null) return new(Achat.Introuvable);
            if (!m.Libre && m.Compte == compte) return new(Achat.DejaAVous);
            long prix = m.Libre ? prixDonnees : m.Prix;
            if (prix <= 0) return new(Achat.PasAVendre);
            if (prixVu != prix) return new(Achat.PrixChange, prix);
            if (kamas < prix) return new(Achat.PasAssez, prix);

            long reste = kamas - prix;
            Exec(c, tx, "UPDATE Characters SET Kamas = $k WHERE Id = $p;", ("$k", reste), ("$p", personnage));
            int rendus = 0;
            if (!m.Libre)
            {
                Exec(c, tx, "INSERT INTO BanqueKamas (Compte, Kamas) VALUES ($c, $k) ON CONFLICT(Compte) DO UPDATE SET Kamas = Kamas + $k;",
                     ("$c", m.Compte), ("$k", prix));
                rendus = Exec(c, tx, "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) SELECT Uid, $c, Gid, Quantite, Effets FROM MaisonCoffreObjets WHERE Instance = $i;",
                              ("$c", m.Compte), ("$i", instance));
                Exec(c, tx, "DELETE FROM MaisonCoffreObjets WHERE Instance = $i;", ("$i", instance));
            }
            Exec(c, tx, @"UPDATE Maisons SET Compte = $c, Personnage = $p, NomProprio = $n, Pseudo = $s, Prix = 0, Code = '',
                          Guilde = 0, DroitsGuilde = 0, AcheteLe = $d WHERE Instance = $i;",
                 ("$c", compte), ("$p", personnage), ("$n", nom ?? ""), ("$s", pseudo ?? ""), ("$d", DateTime.UtcNow.ToString("o")), ("$i", instance));
            tx.Commit();
            return new(Achat.Fait, prix, reste, m.Libre ? 0 : m.Compte, rendus);
        }

        /// <summary>Mettre en vente (prix &gt; 0) ou retirer de la vente (0). Seul le compte propriétaire.</summary>
        public bool MettreEnVente(int instance, long compte, long prix)
            => Modifier("UPDATE Maisons SET Prix = $v WHERE Instance = $i AND Compte = $c AND Compte > 0;", instance, compte, Math.Max(0, prix));

        /// <summary>Le code de la porte (vide : sans code). Seul le compte propriétaire.</summary>
        public bool ChangerCode(int instance, long compte, string code)
            => Modifier("UPDATE Maisons SET Code = $v WHERE Instance = $i AND Compte = $c AND Compte > 0;", instance, compte, string.IsNullOrEmpty(code) ? "" : HacherCode(instance, code));

        /// <summary>Partager la maison avec une guilde (0 : plus de partage) et ses droits. Seul le compte propriétaire.</summary>
        public bool PartagerAvecGuilde(int instance, long compte, long guilde, int droits)
        {
            using var c = Ouvrir();
            return Exec(c, null, "UPDATE Maisons SET Guilde = $g, DroitsGuilde = $d WHERE Instance = $i AND Compte = $c AND Compte > 0;",
                        ("$g", guilde), ("$d", guilde > 0 ? droits : 0), ("$i", instance), ("$c", compte)) == 1;
        }

        private bool Modifier(string sql, int instance, long compte, object valeur)
        {
            using var c = Ouvrir();
            return Exec(c, null, sql, ("$v", valeur), ("$i", instance), ("$c", compte)) == 1;
        }

        private static int Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object)[] p)
        {
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = sql;
            foreach (var (n, v) in p) t.Parameters.AddWithValue(n, v);
            return t.ExecuteNonQuery();
        }

        // ─── Le coffre ─────────────────────────────────────────────────────────────────────────────

        public List<ObjetCoffre> Coffre(int instance)
        {
            var sortie = new List<ObjetCoffre>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Uid, Gid, Quantite, Effets FROM MaisonCoffreObjets WHERE Instance = $i ORDER BY Uid;";
            t.Parameters.AddWithValue("$i", instance);
            using var r = t.ExecuteReader();
            while (r.Read())
                sortie.Add(new ObjetCoffre(r.GetInt64(0), r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), r.IsDBNull(3) ? "" : r.GetString(3)));
            return sortie;
        }

        public ObjetCoffre? DansLeCoffre(int instance, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Gid, Quantite, Effets FROM MaisonCoffreObjets WHERE Instance = $i AND Uid = $u;";
            t.Parameters.AddWithValue("$i", instance);
            t.Parameters.AddWithValue("$u", uid);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetCoffre(uid, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)) : null;
        }

        /// <summary>Un objet du sac du personnage (pas ce qu'il porte), ou null.</summary>
        public ObjetCoffre? DansLeSac(long personnage, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$u", uid);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetCoffre(uid, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)) : null;
        }

        private long UidLibre(long uid, string depuis)
        {
            using var c = Ouvrir();
            if (!DatabaseManager.UidPris(c, uid, sauf: depuis)) return uid;
            long neuf = UidNeuf();
            Console.WriteLine($"[Maisons] Uid {uid} déjà porté par un autre objet : l'objet repart sous l'uid {neuf}.");
            return neuf;
        }

        /// <summary>Du sac au coffre (quantité ≤ 0 ou plus que la pile : toute la pile). Rend l'uid arrivé, ou 0.</summary>
        public long Deposer(int instance, long personnage, long uid, int quantite)
        {
            var o = DansLeSac(personnage, uid);
            if (o == null) return 0;
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            long arrive = bouge >= o.Quantite ? UidLibre(uid, depuis: "CharacterItems") : UidNeuf();
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            int n = Exec(c, tx, bouge >= o.Quantite
                    ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $u;"
                    : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $p AND Uid = $u;",
                ("$p", personnage), ("$u", uid), ("$n", bouge));
            if (n != 1) return 0;
            Exec(c, tx, "INSERT INTO MaisonCoffreObjets (Uid, Instance, Gid, Quantite, Effets) VALUES ($u, $i, $g, $n, $e);",
                 ("$u", arrive), ("$i", instance), ("$g", o.Gid), ("$n", bouge), ("$e", o.Effets));
            tx.Commit();
            return arrive;
        }

        /// <summary>Du coffre au sac de ce personnage (toujours une ligne neuve). Rend l'uid arrivé dans le sac, ou 0.</summary>
        public long Retirer(int instance, long personnage, long uid, int quantite)
            => Retirer(instance, personnage, uid, quantite, regrouper: false)?.Uid ?? 0;

        /// <summary>
        /// Du coffre au sac. Avec <paramref name="regrouper"/>, la part retirée rejoint la pile identique du sac
        /// (même modèle, mêmes effets ; suite de D1b-99 : avant, une pile neuve à chaque retrait), sinon une ligne
        /// neuve. Rend ce qui est arrivé (uid, total de la pile, regroupé ou non), ou null.
        /// </summary>
        public Objets.RegroupementPiles.Arrivee? Retirer(int instance, long personnage, long uid, int quantite, bool regrouper)
        {
            var o = DansLeCoffre(instance, uid);
            if (o == null) return null;
            int bouge = quantite <= 0 || quantite > o.Quantite ? o.Quantite : quantite;
            regrouper = regrouper && Objets.RegroupementPiles.Regrouper(o.Gid);
            // Pris avant la transaction (le donneur d'uid lit la base avec sa propre connexion) ; ne sert pas si
            // la part rejoint une pile du sac.
            long arrive = bouge >= o.Quantite ? UidLibre(uid, depuis: TableCoffre) : UidNeuf();
            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            int n = Exec(c, tx, bouge >= o.Quantite
                    ? "DELETE FROM MaisonCoffreObjets WHERE Instance = $i AND Uid = $u;"
                    : "UPDATE MaisonCoffreObjets SET Quantite = Quantite - $n WHERE Instance = $i AND Uid = $u;",
                ("$i", instance), ("$u", uid), ("$n", bouge));
            if (n != 1) return null;
            var a = Objets.RegroupementPiles.DansLeSac(c, tx, personnage, arrive, o.Gid, bouge, o.Effets, regrouper);
            tx.Commit();
            return a;
        }
    }
}
