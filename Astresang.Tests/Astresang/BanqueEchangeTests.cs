using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-14 : les routes partagées de l'aiguillage.</summary>
    public sealed class AiguillagePartageTests
    {
        private static (byte[] Payload, string Str) Trame(string type)
        {
            string s = "\n\u0013type.ankama.com/" + type + "\u0012\u0002\b\u0001";
            return (Encoding.UTF8.GetBytes(s), s);
        }

        private static GameSession Session()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(4243, 1);
            s.State.CharacterId = 777002;
            s.EnterWorld();
            return s;
        }

        [Fact]
        public async Task La_premiere_route_qui_prend_traite_sinon_le_message_suit_son_chemin()
        {
            string type = "zpa" + Random.Shared.Next(100, 999);
            bool ouvertA = false, ouvertB = false;
            var recus = new List<string>();
            Aiguillage.Inscrire(new RouteMessage(type, "A", _ => { recus.Add("A"); return Task.CompletedTask; }) { Prend = _ => ouvertA });
            Aiguillage.Inscrire(new RouteMessage(type, "B", _ => { recus.Add("B"); return Task.CompletedTask; }) { Prend = _ => ouvertB });
            try
            {
                var session = Session();
                var (p, s) = Trame(type);
                using (SessionContext.Push(session))
                {
                    Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(session, null, p, s));
                    ouvertB = true;
                    Assert.Equal(Aiguillage.Issue.Traite, await Aiguillage.TraiterAsync(session, null, p, s));
                    ouvertA = true;
                    Assert.Equal(Aiguillage.Issue.Traite, await Aiguillage.TraiterAsync(session, null, p, s));
                }
                Assert.Equal(new[] { "B", "A" }, recus);
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public async Task Une_route_sans_condition_passe_apres_les_routes_partagees()
        {
            string type = "zpb" + Random.Shared.Next(100, 999);
            var recus = new List<string>();
            bool prend = false;
            Aiguillage.Inscrire(new RouteMessage(type, "tout", _ => { recus.Add("tout"); return Task.CompletedTask; }));
            Aiguillage.Inscrire(new RouteMessage(type, "si", _ => { recus.Add("si"); return Task.CompletedTask; }) { Prend = _ => prend });
            try
            {
                var session = Session();
                var (p, s) = Trame(type);
                using (SessionContext.Push(session))
                {
                    await Aiguillage.TraiterAsync(session, null, p, s);
                    prend = true;
                    await Aiguillage.TraiterAsync(session, null, p, s);
                }
                Assert.Equal(new[] { "tout", "si" }, recus);
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public async Task Une_condition_qui_plante_ne_prend_pas()
        {
            string type = "zpc" + Random.Shared.Next(100, 999);
            Aiguillage.Inscrire(new RouteMessage(type, "casse", _ => Task.CompletedTask) { Prend = _ => throw new InvalidOperationException("essai") });
            try
            {
                var session = Session();
                var (p, s) = Trame(type);
                using (SessionContext.Push(session))
                    Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(session, null, p, s));
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public void Deux_routes_partagees_du_meme_role_sont_refusees()
        {
            string type = "zpd" + Random.Shared.Next(100, 999);
            Aiguillage.Inscrire(new RouteMessage(type, "même", _ => Task.CompletedTask) { Prend = _ => true });
            try
            {
                Assert.Throws<InvalidOperationException>(() =>
                    Aiguillage.Inscrire(new RouteMessage(type, "même", _ => Task.CompletedTask) { Prend = _ => true }));
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public void La_banque_et_l_echange_sont_declares()
        {
            // Étape D1b-67 : les routes de la classe elle-même ; Aiguillage.Toutes() peut rendre une
            // liste incomplète pendant que d'autres tests font la découverte en parallèle.
            var routes = new RoutesBanqueEchange().Messages().ToList();
            foreach (string code in new[] { "kbl", "kgi", "kcr", "kee", "kep", "kla" })
                Assert.Contains(routes, r => r.Type == code && r.Role.StartsWith("échange", StringComparison.Ordinal));
            foreach (string code in new[] { "kcr", "kee", "kla" })
                Assert.Contains(routes, r => r.Type == code && r.Role.StartsWith("banque", StringComparison.Ordinal));
        }
    }

    /// <summary>Étape D1b-14 : la banque par compte et l'écriture d'un échange, sur une base d'essai.</summary>
    public sealed class BanqueEchangeStockTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "banque-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 5_000_000;

        private const long Compte = 11, Alice = 101, AliceBis = 102, Bob = 201;

        /// <summary>Une épée avec une ligne cachée (réserve de puits, -1) et une signature : tout doit rester.</summary>
        private const string Effets = "[[118,25,0,0],[-1,1234,0,0],[988,0,0,0,\"Forgeron\"]]";

        public BanqueEchangeStockTests()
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
                    (101, 1, 44, 1, 63, '" + Effets.Replace("'", "''") + @"'),
                    (101, 2, 289, 10, 63, '[]'),
                    (101, 3, 45, 1, 1, '[]'),
                    (201, 4, 300, 5, 63, '[[125,3,0,0]]');";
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

        private StockBanque Banque() { var s = StockBanque.Creer(_connexion); s.UidNeuf = () => ++_uid; return s; }
        private StockEchange Echange() => new(_connexion) { UidNeuf = () => ++_uid };

        [Fact]
        public void Un_objet_depose_puis_retire_par_un_autre_personnage_du_compte_revient_identique()
        {
            var b = Banque();
            Assert.Equal(1, b.Deposer(Compte, Alice, 1, 0));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(Effets, b.Objet(Compte, 1)!.Effets);
            Assert.Single(b.Contenu(Compte));
            Assert.Empty(b.Contenu(22));

            Assert.Equal(1, b.Retirer(Compte, AliceBis, 1, 0));
            Assert.Equal(AliceBis, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(Effets, Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 1"));
            Assert.Empty(b.Contenu(Compte));
        }

        [Fact]
        public void Une_pile_partagee_garde_son_uid_d_un_cote_et_en_prend_un_neuf_de_l_autre()
        {
            var b = Banque();
            long arrive = b.Deposer(Compte, Alice, 2, 4);
            Assert.NotEqual(2, arrive);
            Assert.Equal(6L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 2"));
            Assert.Equal(4, b.Objet(Compte, arrive)!.Quantite);

            long revenu = b.Retirer(Compte, Alice, arrive, 1);
            Assert.NotEqual(arrive, revenu);
            Assert.Equal(3, b.Objet(Compte, arrive)!.Quantite);
            Assert.Equal(1L, Valeur($"SELECT Quantity FROM CharacterItems WHERE Uid = {revenu}"));
        }

        [Fact]
        public void Un_objet_porte_ou_d_un_autre_ne_va_pas_a_la_banque()
        {
            var b = Banque();
            Assert.Equal(0, b.Deposer(Compte, Alice, 3, 0));   // porté
            Assert.Equal(0, b.Deposer(Compte, Alice, 4, 0));   // à Bob
            Assert.Equal(0, b.Retirer(22, Bob, 1, 0));          // pas dans sa banque
        }

        [Fact]
        public void Les_kamas_vont_et_viennent_sans_se_creer()
        {
            var b = Banque();
            Assert.Equal((700L, 300L), b.BougerKamas(Compte, Alice, 1000, 300));
            Assert.Null(b.BougerKamas(Compte, Alice, 700, 701));      // pas assez dans le sac
            Assert.Null(b.BougerKamas(Compte, AliceBis, 0, -301));    // pas assez à la banque
            Assert.Equal((100L, 200L), b.BougerKamas(Compte, AliceBis, 0, -100));
            Assert.Equal(200L, b.Kamas(Compte));
            Assert.Equal(100L, Valeur("SELECT Kamas FROM Characters WHERE Id = 102"));
        }

        [Fact]
        public void L_ouverture_se_paie_dans_le_sac_puis_dans_la_banque()
        {
            var b = Banque();
            b.BougerKamas(Compte, Alice, 1000, 300);                       // sac 700, banque 300
            Assert.Equal((0L, 100L), b.Payer(Compte, Alice, 700, 900));   // 700 du sac, 200 de la banque
            Assert.Null(b.Payer(Compte, Alice, 0, 101));                   // pas assez en tout
            Assert.Equal((5L, 100L), b.Payer(Compte, Alice, 5, 0));        // coffre vide : gratuit
            Assert.Equal(100L, b.Kamas(Compte));
            Assert.Equal(0L, Valeur("SELECT Kamas FROM Characters WHERE Id = 101"));
        }

        [Fact]
        public void Un_echange_objet_contre_kamas_s_ecrit_d_un_coup()
        {
            var e = Echange();
            var offreAlice = e.Lire(Alice, new Dictionary<long, int> { [1] = 1, [2] = 3 })!;
            var offreBob = e.Lire(Bob, new Dictionary<long, int>())!;
            var r = e.Transferer(Alice, 1000, offreAlice, 0, Bob, 500, offreBob, 450);
            Assert.NotNull(r);
            Assert.Equal(1450, r!.KamasA);
            Assert.Equal(50, r.KamasB);
            Assert.Equal(1450L, Valeur("SELECT Kamas FROM Characters WHERE Id = 101"));
            Assert.Equal(50L, Valeur("SELECT Kamas FROM Characters WHERE Id = 201"));

            // La pile entière garde sa ligne, son uid et ses effets, lignes cachées comprises.
            Assert.Equal(Bob, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(Effets, Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 1"));
            // La pile partagée : 7 restent à Alice, 3 arrivent chez Bob sous un uid neuf.
            Assert.Equal(7L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 2 AND CharacterId = 101"));
            var neuf = r.RecusParB.Single(o => o.Gid == 289);
            Assert.NotEqual(2, neuf.Uid);
            Assert.Equal(3L, Valeur($"SELECT Quantity FROM CharacterItems WHERE Uid = {neuf.Uid} AND CharacterId = 201"));
            Assert.Empty(r.RecusParA);
        }

        [Theory]
        [InlineData(false, 2L, 2L)]
        [InlineData(true, 21L, 5L)]
        public void Une_pile_entiere_recue_ne_depasse_pas_la_capacite_et_annonce_le_bon_uid(
            bool autrePile, long uid, long total)
        {
            Valeur("UPDATE CharacterItems SET Quantity = 2 WHERE Uid = 2;" +
                   $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES ({Bob}, 20, 289, {int.MaxValue - 1}, '[]');");
            if (autrePile)
                Valeur($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES ({Bob}, 21, 289, 3, '[]');");

            var e = Echange();
            var offre = e.Lire(Alice, new Dictionary<long, int> { [2] = 2 })!;
            var resultat = e.Transferer(Alice, 1000, offre, 0, Bob, 500, Array.Empty<ObjetTransfere>(), 0);

            Assert.NotNull(resultat);
            Assert.Equal(uid, Assert.Single(resultat.RecusParB).Uid);
            Assert.Equal(total, Valeur($"SELECT Quantity FROM CharacterItems WHERE CharacterId = {Bob} AND Uid = {uid}"));
            Assert.Equal((long)int.MaxValue - 1, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 20"));
            Assert.Equal(0L, Valeur($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = 0 OR (CharacterId = {Alice} AND Uid = 2)"));
        }

        [Fact]
        public void Un_objet_qui_manque_annule_tout()
        {
            var e = Echange();
            Assert.Null(e.Lire(Alice, new Dictionary<long, int> { [2] = 11 }));   // plus qu'il n'en a
            Assert.Null(e.Lire(Alice, new Dictionary<long, int> { [3] = 1 }));    // porté
            var offre = e.Lire(Alice, new Dictionary<long, int> { [1] = 1 })!;
            // Entre-temps, l'objet est parti : rien ne doit être écrit, kamas compris.
            Valeur("UPDATE CharacterItems SET Position = 1 WHERE Uid = 1");
            Assert.Null(e.Transferer(Alice, 1000, offre, 0, Bob, 500, new List<ObjetTransfere>(), 100));
            Assert.Equal(1000L, Valeur("SELECT Kamas FROM Characters WHERE Id = 101"));
            Assert.Equal(500L, Valeur("SELECT Kamas FROM Characters WHERE Id = 201"));
            Assert.Equal(Alice, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));
        }

        [Fact]
        public void On_ne_donne_pas_plus_de_kamas_qu_on_en_a()
            => Assert.Null(Echange().Transferer(Alice, 1000, new List<ObjetTransfere>(), 1001, Bob, 500, new List<ObjetTransfere>(), 0));
    }

    /// <summary>Étape D1b-14 : banquiers et messages.</summary>
    public sealed class BanqueEchangeProtocoleTests
    {
        [Fact]
        public void Le_banquier_de_bonta_ouvre_la_banque_par_sa_reponse()
        {
            Assert.True(Banque.EstBanquier(6394));
            Assert.True(Banque.EstConsultation(6394, 63534));
            Assert.False(Banque.EstConsultation(6394, 63536));   // « modalités d'ouverture »
            Assert.False(Banque.EstConsultation(6395, 63534));   // pas un banquier
            Assert.Equal(new long[] { 63535 }, Banque.RepliquesDuBanquier(6394));
            Assert.Empty(Banque.RepliquesDuBanquier(1));
        }

        [Fact]
        public void La_banque_s_ouvre_avec_les_nombres_mesures()
        {
            var champs = ProtoMessage.Parse(ProtocoleBanque.Ouverte()).Fields;
            Assert.Equal(int.MaxValue, champs.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(16, champs.Single(f => f.FieldNumber == 3).VarIntValue);
            var iwb = ProtoMessage.Parse(ProtocoleBanque.Contenu(new[] { new StockBanque.ObjetBanque(9, 44, 2, "[]") }, 1234)).Fields;
            Assert.Single(iwb, f => f.FieldNumber == 1);
            Assert.Equal(1234, iwb.Single(f => f.FieldNumber == 2).VarIntValue);
        }

        [Fact]
        public void Une_demande_d_echange_n_est_pas_une_commission()
        {
            static byte[] Kbl(int type) => ConnectionProtocol.Push("kbl", Pb.New().Var(1, 42).Var(3, type).Build());
            Assert.True(RoutesBanqueEchange.EstDemandeDEchange(Kbl(1)));
            Assert.False(RoutesBanqueEchange.EstDemandeDEchange(Kbl(10)));
            Assert.False(RoutesBanqueEchange.EstDemandeDEchange(Kbl(11)));
        }

        [Fact]
        public void Les_messages_de_l_echange_portent_le_type_1_et_le_drapeau_de_l_autre()
        {
            var kfz = ProtoMessage.Parse(ProtocoleEchange.Demande(5, 6)).Fields;
            Assert.Equal(5, kfz.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(6, kfz.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal(1, kfz.Single(f => f.FieldNumber == 4).VarIntValue);
            Assert.Equal(1, ProtoMessage.Parse(ProtocoleEchange.Ouverture()).Fields.Single().VarIntValue);
            var ket = ProtoMessage.Parse(ProtocoleEchange.KamasModifies(450, autre: true)).Fields;
            Assert.Equal(450, ket.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(1, ket.Single(f => f.FieldNumber == 3).VarIntValue);
            var khd = ProtoMessage.Parse(ProtocoleEchange.Fin(true)).Fields;
            Assert.Equal(1, khd.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(11, khd.Single(f => f.FieldNumber == 3).VarIntValue);
        }
    }
}
