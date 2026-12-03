using System;
using System.IO;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-48 (restes de la banque) : une pile identique déposée s'ajoute à celle qui est déjà en
    /// banque (même objet, mêmes effets), comme l'officiel et le coffre de guilde ; ce que le sac et la
    /// banque affichent ensuite est la quantité totale (ivj pour le sac, itd pour la banque).
    /// </summary>
    public sealed class BanqueRestesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "banque48-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 7_000_000;

        private const long Compte = 11, Alice = 101, AliceBis = 102;
        private const int Ble = 289, Epee = 44;
        private const string EffetsEpee = "[[118,25,0,0],[-1,1234,0,0]]";
        private const string EffetsAutreEpee = "[[118,24,0,0]]";

        public BanqueRestesTests()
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
                INSERT INTO Characters VALUES (101, 11, 0), (102, 11, 0);
                INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                    (101, 1, 289, 37, 63, '[]'),
                    (102, 2, 289, 8, 63, '[]'),
                    (101, 3, 44, 1, 63, '" + EffetsEpee + @"'),
                    (101, 4, 44, 1, 63, '" + EffetsEpee + @"'),
                    (101, 5, 44, 1, 63, '" + EffetsAutreEpee + @"');";
            t.ExecuteNonQuery();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private long Quantite(long perso, long uid)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = $"SELECT IFNULL(SUM(Quantity), 0) FROM CharacterItems WHERE CharacterId = {perso} AND Uid = {uid};";
            return (long)t.ExecuteScalar()!;
        }

        private StockBanque Banque() { var s = StockBanque.Creer(_connexion); s.UidNeuf = () => ++_uid; return s; }

        [Fact]
        public void Deux_depots_partiels_de_ble_font_une_seule_pile_en_banque_et_le_sac_garde_le_bon_reste()
        {
            var b = Banque();
            long premier = b.Deposer(Compte, Alice, 1, 10);
            Assert.Equal(27, Quantite(Alice, 1));                      // 37 − 10 : ce que ivj dira au sac
            long second = b.Deposer(Compte, Alice, 1, 5);
            Assert.Equal(premier, second);                             // la même pile
            Assert.Equal(22, Quantite(Alice, 1));
            var pile = Assert.Single(b.Contenu(Compte));
            Assert.Equal(15, pile.Quantite);                           // ce que itd dira à la banque

            // Le sac reçoit la quantité totale qui reste (ivj), jamais un ajout (iua).
            byte[]? ivj = ConnectionProtocol.ReadPayload(Server.Ajouts.Banque.Banque.ResteDuSac(1, b.DansLeSac(Alice, 1)), Op.Ivj);
            Assert.NotNull(ivj);
            var corps = ProtoMessage.Parse(ivj!).Fields.Single(f => f.FieldNumber == 3).BytesValue;
            Assert.Equal(1, Server.Ajouts.Banque.Champs.Var(corps, 2));     // l'uid de la pile du sac
            Assert.Equal(22, Server.Ajouts.Banque.Champs.Var(corps, 3));    // ce qui reste, en tout
        }

        [Fact]
        public void Un_autre_personnage_du_compte_ajoute_sa_pile_entiere_a_la_meme_pile()
        {
            var b = Banque();
            long pile = b.Deposer(Compte, Alice, 1, 10);
            Assert.Equal(pile, b.Deposer(Compte, AliceBis, 2, 0));    // ses 8 blés, pile entière
            Assert.Equal(0, Quantite(AliceBis, 2));                    // partis de son sac
            Assert.Equal(18, Assert.Single(b.Contenu(Compte)).Quantite);
            Assert.Null(b.Objet(Compte, 2));                           // pas de seconde ligne sous son uid
        }

        [Fact]
        public void Des_effets_differents_ne_se_melangent_pas_et_des_effets_identiques_se_regroupent()
        {
            var b = Banque();
            long a = b.Deposer(Compte, Alice, 3, 0);
            long jumelle = b.Deposer(Compte, Alice, 4, 0);
            long autre = b.Deposer(Compte, Alice, 5, 0);
            Assert.Equal(a, jumelle);
            Assert.NotEqual(a, autre);
            Assert.Equal(2, b.Objet(Compte, a)!.Quantite);
            Assert.Equal(EffetsEpee, b.Objet(Compte, a)!.Effets);     // ligne cachée intacte
            Assert.Equal(EffetsAutreEpee, b.Objet(Compte, autre)!.Effets);
            Assert.Equal(2, b.Contenu(Compte).Count);
        }

        [Fact]
        public void Retirer_une_part_de_la_pile_regroupee_rend_la_quantite_juste_des_deux_cotes()
        {
            var b = Banque();
            long pile = b.Deposer(Compte, Alice, 1, 10);
            b.Deposer(Compte, Alice, 1, 5);
            long recu = b.Retirer(Compte, Alice, pile, 4);
            Assert.NotEqual(pile, recu);
            Assert.Equal(11, b.Objet(Compte, pile)!.Quantite);        // itd : 11 en banque
            Assert.Equal(4, Quantite(Alice, recu));                    // iua : un objet neuf de 4
            Assert.Equal(37, Quantite(Alice, 1) + Quantite(Alice, recu) + b.Objet(Compte, pile)!.Quantite);
        }

        [Fact]
        public void Sans_le_reglage_chaque_depot_fait_sa_pile_comme_avant()
        {
            var b = Banque();
            long premier = b.Deposer(Compte, Alice, 1, 10, regrouper: false);
            long second = b.Deposer(Compte, Alice, 1, 5, regrouper: false);
            Assert.NotEqual(premier, second);
            Assert.Equal(new[] { 10, 5 }, b.Contenu(Compte).Select(o => o.Quantite).OrderByDescending(q => q));
        }

        [Fact]
        public void Le_reglage_de_regroupement_est_declare_oui_par_defaut()
        {
            var r = Assert.Single(new ReglagesBanque().Declarer(), x => x.Cle == ReglagesBanque.RegrouperPiles);
            Assert.Equal("true", r.Defaut);
        }
    }
}
