using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Ajouts.VentePnj;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Étape D1b-141 : tests d'attaque sur les failles de <c>FAILLES.md</c> (étape D1b-138).
    /// Chaque test forge l'entrée d'un attaquant (quantité négative, prix négatif, débordement,
    /// kamas qu'il n'a pas, texte d'injection SQL) et prouve que le serveur refuse sans jamais
    /// créer de kamas ni d'objets. Les contrôles visés vivent dans les magasins/stocks (le point par
    /// lequel passe toute écriture), car le handler s'appuie dessus.
    /// </summary>
    public sealed class AttaquesEconomieTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "attaques-d141-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 9_000_000;

        private const long Compte = 11, Alice = 101, AliceBis = 102, Bob = 201;

        public AttaquesEconomieTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                    Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                INSERT INTO Characters VALUES (101, 11, 1000), (102, 11, 0), (201, 22, 500);
                INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                    (101, 1, 44, 1, 63, '[]'),
                    (101, 2, 289, 10, 63, '[]'),
                    (201, 4, 300, 5, 63, '[]');";
            t.ExecuteNonQuery();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private object? Valeur(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return t.ExecuteScalar();
        }

        private void Exec(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        private StockBanque Banque() { var s = StockBanque.Creer(_connexion); s.UidNeuf = () => ++_uid; return s; }
        private StockEchange Echange() => new(_connexion) { UidNeuf = () => ++_uid };
        private MagasinVente VentePnj() => new(_connexion);

        // ─── Faille 1 : quantité négative / énorme (banque, vente PNJ, échange) ──────────────

        [Theory]
        [InlineData(-1)]
        [InlineData(int.MinValue)]
        [InlineData(int.MaxValue)]
        public void Banque_une_quantite_hostile_ne_depose_jamais_plus_que_la_pile(int quantite)
        {
            var b = Banque();
            // La pile 2 a 10. Une quantité ≤ 0 ou énorme dépose toute la pile, jamais davantage.
            long arrive = b.Deposer(Compte, Alice, 2, quantite);
            Assert.True(arrive != 0);
            // Rien n'est créé : au plus 10 en banque, et plus rien dans le sac.
            long enBanque = Convert.ToInt64(Valeur("SELECT COALESCE(SUM(Quantite),0) FROM BanqueObjets WHERE Compte = 11"));
            Assert.Equal(10L, enBanque);
            Assert.Equal(0L, Convert.ToInt64(Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 2")));
        }

        [Fact]
        public void VentePnj_une_demande_valide_fait_bien_une_ligne()
        {
            // Témoin : avec une quantité et un prix corrects, Preparer produit bien une ligne.
            // Sans ce témoin, un rejet pourrait venir d'un objet introuvable et non du contrôle visé.
            var (lignes, rejets) = VentePnj().Preparer(Alice, new[] { (2L, 3L) }, _ => 7);
            Assert.Empty(rejets);
            var ligne = Assert.Single(lignes);
            Assert.Equal(3, ligne.Quantite);
            Assert.Equal(7, ligne.PrixUnitaire);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(int.MinValue)]
        [InlineData(int.MaxValue)]
        public void VentePnj_une_quantite_hostile_est_rejetee_pour_la_quantite(int quantite)
        {
            var m = VentePnj();
            // Prix fixé par le serveur (jamais par le client) ; on en donne un positif : le seul motif possible est la quantité.
            var (lignes, rejets) = m.Preparer(Alice, new[] { (2L, (long)quantite) }, _ => 7);
            Assert.Empty(lignes);
            Assert.Contains("quantité", Assert.Single(rejets).Motif);
        }

        [Fact]
        public void VentePnj_un_prix_de_rachat_non_positif_est_rejete_pour_le_prix()
        {
            // Quantité valide (3 sur 10) : le seul motif possible est le prix de rachat.
            var (lignes, rejets) = VentePnj().Preparer(Alice, new[] { (2L, 3L) }, _ => 0);
            Assert.Empty(lignes);
            Assert.Contains("rachat", Assert.Single(rejets).Motif);
        }

        [Fact]
        public void Echange_une_quantite_au_dela_de_la_pile_annule_tout()
        {
            var e = Echange();
            // Témoin : une quantité valide (5 sur 10) donne bien une offre.
            Assert.NotNull(e.Lire(Alice, new Dictionary<long, int> { [2] = 5 }));
            // Alice n'a que 10 de l'uid 2 : en offrir 11 (ou -1) ne lit aucune offre.
            Assert.Null(e.Lire(Alice, new Dictionary<long, int> { [2] = 11 }));
            Assert.Null(e.Lire(Alice, new Dictionary<long, int> { [2] = -1 }));
        }

        // ─── Faille 1/5 : kamas qu'on n'a pas, kamas négatifs (banque, échange) ──────────────

        [Fact]
        public void Banque_ne_cree_pas_de_kamas_avec_un_montant_hostile()
        {
            var b = Banque();
            // Déposer plus que le sac : refusé. Retirer plus que la banque : refusé (banque vide).
            Assert.Null(b.BougerKamas(Compte, Alice, 1000, 1001));
            Assert.Null(b.BougerKamas(Compte, Alice, 1000, -1));   // rien à la banque
            Assert.Null(b.BougerKamas(Compte, Alice, 1000, long.MinValue));   // retrait énorme : rien à la banque
            Assert.Equal(0L, b.Kamas(Compte));
        }

        [Theory]
        [InlineData(-5, 0)]      // Alice donne un montant négatif
        [InlineData(0, -5)]      // Bob donne un montant négatif
        [InlineData(1001, 0)]    // Alice donne plus de kamas qu'elle n'en a (1000)
        [InlineData(0, 501)]     // Bob donne plus qu'il n'en a (500)
        public void Echange_un_montant_de_kamas_hostile_n_ecrit_rien(long donneA, long donneB)
        {
            var e = Echange();
            Assert.Null(e.Transferer(Alice, 1000, new List<ObjetTransfere>(), donneA,
                                     Bob, 500, new List<ObjetTransfere>(), donneB));
            Assert.Equal(1000L, Convert.ToInt64(Valeur("SELECT Kamas FROM Characters WHERE Id = 101")));
            Assert.Equal(500L, Convert.ToInt64(Valeur("SELECT Kamas FROM Characters WHERE Id = 201")));
        }

        // ─── Durcissement D1b-141 (relecture Codex) : pas de débordement de solde ───────────

        [Fact]
        public void Banque_un_depot_qui_ferait_deborder_la_banque_est_refuse()
        {
            var b = Banque();
            b.CreerTables();
            // La banque est déjà presque à 2^63 : y déposer 100 de plus déborderait.
            Exec($"INSERT INTO BanqueKamas (Compte, Kamas) VALUES ({Compte}, {long.MaxValue - 10});");
            Assert.Null(b.BougerKamas(Compte, Alice, 100, 100));
            Assert.Equal(long.MaxValue - 10, b.Kamas(Compte));   // inchangé
        }

        [Fact]
        public void Echange_deux_fortunes_enormes_ne_debordent_pas_vers_un_solde_negatif()
        {
            Exec($"UPDATE Characters SET Kamas = {long.MaxValue} WHERE Id = 101;");
            Exec($"UPDATE Characters SET Kamas = {long.MaxValue} WHERE Id = 201;");
            var e = Echange();
            // Bob donne 5 à Alice : finA = 2^63-1 + 5 déborderait → refus, rien écrit.
            Assert.Null(e.Transferer(Alice, long.MaxValue, new List<ObjetTransfere>(), 0,
                                     Bob, long.MaxValue, new List<ObjetTransfere>(), 5));
            Assert.Equal(long.MaxValue, Convert.ToInt64(Valeur("SELECT Kamas FROM Characters WHERE Id = 101")));
            Assert.Equal(long.MaxValue, Convert.ToInt64(Valeur("SELECT Kamas FROM Characters WHERE Id = 201")));
        }
    }

    /// <summary>
    /// Étape D1b-141 · Faille 2 : prix de l'HDV. La taxe se calcule sur 128 bits (D1b-129) : un prix
    /// proche de 2^63 ne déborde pas, et la taxe reste bornée à long.MaxValue.
    /// </summary>
    public sealed class AttaquesHdvPrixTests
    {
        [Fact]
        public void La_taxe_d_un_prix_enorme_ne_deborde_pas()
        {
            Assert.Equal(0, GestesHdv.Taxe(long.MaxValue, 0));      // taxe à 0 %
            Assert.Equal(0, GestesHdv.Taxe(-1, 10));               // prix non positif : pas de taxe
            // À 100 %, la taxe d'un prix de 2^63-1 vaut le prix : le calcul sur 128 bits la borne à long.MaxValue
            // au lieu de déborder vers un nombre négatif (ce qu'un produit sur 64 bits aurait fait).
            Assert.Equal(long.MaxValue, GestesHdv.Taxe(long.MaxValue, 100));
            // À 1 %, une taxe positive et plausible (≈ prix/100), jamais négative.
            long taxe1 = GestesHdv.Taxe(long.MaxValue, 1);
            Assert.True(taxe1 > 0);
            Assert.True(taxe1 < long.MaxValue / 50);               // de l'ordre du centième, pas un débordement
        }

        [Fact]
        public void Seuls_les_lots_du_client_sont_acceptes()
        {
            // Les lots autorisés sont 1, 10, 100, 1000 : une quantité arbitraire (dont négative) n'en est pas.
            Assert.Contains(1, HotelsDeVente.Lots);
            Assert.DoesNotContain(-1, HotelsDeVente.Lots);
            Assert.DoesNotContain(7, HotelsDeVente.Lots);
            Assert.DoesNotContain(int.MaxValue, HotelsDeVente.Lots);
        }
    }

    /// <summary>
    /// Étape D1b-141 · Faille 14 : injection SQL par du texte. La liste des comptes du panel
    /// (<c>MagasinFiches</c>, lignes 174/183 de FAILLES.md) utilise des paramètres pour le texte de
    /// recherche, et des entiers (jamais du texte) pour les listes d'identifiants. On prouve qu'un
    /// texte d'injection ne révèle rien et ne casse rien.
    /// </summary>
    public sealed class AttaquesSqlMagasinFichesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "attaques-sql-d141-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;

        public AttaquesSqlMagasinFichesTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE Accounts (
                    Id INTEGER PRIMARY KEY, Login TEXT, Nickname TEXT, Role INTEGER DEFAULT 1, Email TEXT,
                    Etat TEXT DEFAULT 'actif', CompteTest INTEGER DEFAULT 0, MulticompteAutorise INTEGER DEFAULT 0,
                    VpnAutorise INTEGER DEFAULT 0, CreeLe TEXT, DerniereConnexion TEXT);
                INSERT INTO Accounts (Id, Login, Nickname, Email) VALUES
                    (1, 'alice', 'Alice', 'a@ex.fr'),
                    (2, 'bob', 'Bob', 'b@ex.fr'),
                    (3, 'staff', 'Staff', 's@ex.fr');";
            t.ExecuteNonQuery();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private long NombreDeComptes()
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT COUNT(*) FROM Accounts;";
            return Convert.ToInt64(t.ExecuteScalar());
        }

        [Theory]
        [InlineData("' OR '1'='1")]
        [InlineData("'; DROP TABLE Accounts;--")]
        [InlineData("1); DELETE FROM Accounts;--")]
        [InlineData("%")]
        [InlineData("_")]
        public void Une_recherche_d_injection_ne_revele_rien_et_ne_casse_rien(string injection)
        {
            var m = new MagasinFiches(_connexion);
            var liste = m.Liste(injection, FiltreComptes.Tous, 100, 0);
            // Aucune ligne ne correspond à ce texte (il n'est pris que comme une valeur LIKE échappée).
            Assert.Empty(liste);
            // Les trois comptes sont toujours là : rien n'a été supprimé.
            Assert.Equal(3, NombreDeComptes());
        }

        [Fact]
        public void La_recherche_normale_marche_toujours()
        {
            var m = new MagasinFiches(_connexion);
            Assert.Single(m.Liste("alice", FiltreComptes.Tous, 100, 0));
            Assert.Equal(3, m.Liste("", FiltreComptes.Tous, 100, 0).Count);
        }

        [Fact]
        public void La_liste_d_identifiants_en_masse_ne_prend_que_des_entiers()
        {
            var m = new MagasinFiches(_connexion);
            // Existants ne reçoit que des entiers : impossible d'y glisser du texte. Il rend les comptes vrais.
            var existants = m.Existants(new long[] { 1, 2, 999 });
            Assert.Equal(new HashSet<long> { 1, 2 }, existants);
            Assert.Equal(3, NombreDeComptes());
        }
    }
}
