using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Ajouts.Prereglages;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-99 : les défauts vus à l'écran par le bot (lot 2). 1) Un ensemble renommé dans sa fiche se montre
    /// tout de suite ; « Sauvegarder » (ihs) et « Annuler » (igo) ont leur réponse. 2) L'objet qui arrive dans le sac
    /// par l'échange ou le retrait de banque rejoint la pile identique (l'HDV : HdvVentesTests).
    /// </summary>
    [Collection("Prereglages")]
    public sealed class DefautsVusEcranLot2Tests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "d1b99-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 7_000_000;
        private const long Compte = 11, Alice = 101, Bob = 201;

        public DefautsVusEcranLot2Tests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            Sql(@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                  CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                      Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                  INSERT INTO Characters VALUES (101, 11, 1000), (201, 22, 500);
                  INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                      (101, 2, 289, 10, 63, '[]'),
                      (201, 9, 289, 5, 63, '[]'),
                      (201, 10, 2414, 1, 63, '[[118,25,0,0]]');");
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private void Sql(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        private object? Valeur(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return t.ExecuteScalar();
        }

        // ── 1. Préréglages ──

        private static Prereglage P(string uuid, string nom) => new(uuid, 1, nom, 3, Array.Empty<ObjetPrereglage>(), DateTime.UtcNow, 0);

        [Fact]
        public void Sauvegarder_et_annuler_sont_reconnus_et_ont_leur_reponse()
        {
            Assert.Single(ServicePrereglages.Routes, r => r.Op == "ihs");
            Assert.Single(ServicePrereglages.Routes, r => r.Op == "igo");

            // iim { f2 réussi } : eqq.bbfk ne lance che que si f2 est vrai.
            var iim = ProtoMessage.Parse(ServicePrereglages.ReponseSauvegarde(true)).Fields;
            Assert.Equal(1UL, (ulong)iim.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Empty(ServicePrereglages.ReponseSauvegarde(false));

            // iie { f1 ihr (uuid en f10), f2 réussi }.
            var iie = ProtoMessage.Parse(ServicePrereglages.ReponseAbandon(P("uuid-a", "Terre"), null)).Fields.ToList();
            Assert.Equal(1UL, (ulong)iie.Single(f => f.FieldNumber == 2).VarIntValue);
            var ihr = ProtoMessage.Parse(iie.Single(f => f.FieldNumber == 1).BytesValue).Fields;
            Assert.Equal("uuid-a", Encoding.UTF8.GetString(ihr.Single(f => f.FieldNumber == 10).BytesValue));
            Assert.Equal("Terre", Encoding.UTF8.GetString(ihr.Single(f => f.FieldNumber == 4).BytesValue));
            Assert.Empty(ServicePrereglages.ReponseAbandon(null, null));
        }

        [Fact]
        public void Apres_un_renommage_la_liste_part_sans_l_ensemble_puis_l_ensemble_renomme_par_igk()
        {
            var tous = new[] { P("uuid-a", "Essai A"), P("uuid-b", "Terre"), P("uuid-c", "Feu") };
            var trames = ServicePrereglages.TramesRenommage(tous, tous[1], null).ToList();
            Assert.Equal(2, trames.Count);

            byte[] ihb = ConnectionProtocol.ReadPayload(trames[0], ServicePrereglages.Liste)!;
            Assert.NotNull(ihb);
            var cles = ProtoMessage.Parse(ihb).Fields.Where(f => f.FieldNumber == 1)
                .Select(f => Encoding.UTF8.GetString(ProtoMessage.Parse(f.BytesValue).Fields.Single(g => g.FieldNumber == 1).BytesValue))
                .ToList();
            Assert.Equal(new[] { "uuid-a", "uuid-c" }, cles);                     // le renommé n'y est pas : pas de doublon

            byte[] igk = ConnectionProtocol.ReadPayload(trames[1], ServicePrereglages.Cree)!;
            Assert.NotNull(igk);
            var igi = ProtoMessage.Parse(ProtoMessage.Parse(igk).Fields.Single(f => f.FieldNumber == 1).BytesValue).Fields;
            var ihr = ProtoMessage.Parse(igi.Single(f => f.FieldNumber == 1).BytesValue).Fields;
            Assert.Equal("uuid-b", Encoding.UTF8.GetString(ihr.Single(f => f.FieldNumber == 10).BytesValue));
            Assert.Equal("Terre", Encoding.UTF8.GetString(ihr.Single(f => f.FieldNumber == 4).BytesValue));
            Assert.True(ServicePrereglages.RenommageDirect());                    // réglage absent : oui
        }

        // ── 2. Piles ──

        [Fact]
        public void Les_effets_se_comparent_sans_les_espaces()
        {
            Assert.True(RegroupementPiles.MemesEffets("[[118, 25, 0, 0]]", "[[118,25,0,0]]"));
            Assert.True(RegroupementPiles.MemesEffets("[ ]", null));
            Assert.False(RegroupementPiles.MemesEffets("[[118,25,0,0]]", "[[118,26,0,0]]"));
        }

        [Fact]
        public void Le_retrait_de_banque_rejoint_la_pile_du_sac()
        {
            var b = StockBanque.Creer(_connexion);
            b.UidNeuf = () => ++_uid;
            long enBanque = b.Deposer(Compte, Alice, 2, 4);                       // 6 restent dans le sac
            Assert.Equal(6L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 2"));

            var a = b.Retirer(Compte, Alice, enBanque, 1, regrouper: true)!;     // une part
            Assert.True(a.Regroupe);
            Assert.Equal(2, a.Uid);
            Assert.Equal(7, a.Total);

            var tout = b.Retirer(Compte, Alice, enBanque, 0, regrouper: true)!;  // le reste
            Assert.Equal(2, tout.Uid);
            Assert.Equal(10, tout.Total);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = 101 AND Gid = 289"));
            Assert.Empty(b.Contenu(Compte));

            // Sans pile identique dans le sac : une ligne neuve, comme avant.
            Sql("UPDATE CharacterItems SET Effects = '[[1,1,0,0]]' WHERE Uid = 2;");
            long encore = b.Deposer(Compte, Alice, 2, 3, regrouper: false);
            Sql("UPDATE CharacterItems SET Effects = '[]' WHERE Uid = 2;");
            Sql($"UPDATE BanqueObjets SET Effets = '[[2,2,0,0]]' WHERE Uid = {encore};");
            var autre = b.Retirer(Compte, Alice, encore, 0, regrouper: true)!;
            Assert.False(autre.Regroupe);
            Assert.Equal(2L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = 101 AND Gid = 289"));
        }

        [Fact]
        public void L_echange_ajoute_a_la_pile_de_celui_qui_recoit()
        {
            var e = new StockEchange(_connexion) { UidNeuf = () => ++_uid };

            // Une part (3 des 10 d'Alice) : chez Bob, sa pile 9 passe de 5 à 8.
            var r = e.Transferer(Alice, 1000, e.Lire(Alice, new Dictionary<long, int> { [2] = 3 })!, 0,
                                 Bob, 500, new List<ObjetTransfere>(), 0)!;
            Assert.Equal(9, r.RecusParB.Single().Uid);
            Assert.Equal(8L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 9"));
            Assert.Equal(7L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 2"));

            // La pile entière (7) : la ligne d'Alice part, celle de Bob passe à 15.
            r = e.Transferer(Alice, 1000, e.Lire(Alice, new Dictionary<long, int> { [2] = 7 })!, 0,
                             Bob, 500, new List<ObjetTransfere>(), 0)!;
            Assert.Equal(9, r.RecusParB.Single().Uid);
            Assert.Equal(15L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 9"));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 2"));
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = 201 AND Gid = 289"));

            // Un objet que l'autre n'a pas : il change seulement de propriétaire (même uid).
            r = e.Transferer(Bob, 500, e.Lire(Bob, new Dictionary<long, int> { [10] = 1 })!, 0,
                             Alice, 1000, new List<ObjetTransfere>(), 0)!;
            Assert.Equal(10, r.RecusParB.Single().Uid);
            Assert.Equal(Alice, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 10"));
        }

        [Fact]
        public void Une_arrivee_dans_une_pile_part_en_ivj_avec_le_total()
        {
            var session = GameSession.SinSocket();
            byte[] trame;
            using (SessionContext.Push(session))
            {
                trame = RegroupementPiles.Suivre(new RegroupementPiles.Arrivee(42, 15, true), 289, 7, "[]");
                Assert.Equal(15, Server.Managers.Equipment.ByUid(42)!.Quantity);   // le sac en mémoire a le total
            }
            byte[]? ivj = ConnectionProtocol.ReadPayload(trame, Op.Ivj);
            Assert.NotNull(ivj);
            var f3 = ProtoMessage.Parse(ProtoMessage.Parse(ivj!).Fields.Single(f => f.FieldNumber == 3).BytesValue).Fields;
            Assert.Equal(42UL, (ulong)f3.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal(15UL, (ulong)f3.Single(f => f.FieldNumber == 3).VarIntValue);
        }

        // D1b-99 (suite) : vu à l'écran, une pile de 10 dont 1 part à l'HDV montrait 19 (iua ajoute) au lieu de 9.
        [Fact]
        public void Le_reste_d_une_pile_mise_en_vente_part_en_ivj_avec_son_total()
        {
            byte[] trame = Server.Ajouts.Hdv.GestesHdv.ResteDuSac(42, 9);
            Assert.Null(ConnectionProtocol.ReadPayload(trame, Op.Iua));
            byte[]? ivj = ConnectionProtocol.ReadPayload(trame, Op.Ivj);
            Assert.NotNull(ivj);
            var f3 = ProtoMessage.Parse(ProtoMessage.Parse(ivj!).Fields.Single(f => f.FieldNumber == 3).BytesValue).Fields;
            Assert.Equal(42UL, (ulong)f3.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal(9UL, (ulong)f3.Single(f => f.FieldNumber == 3).VarIntValue);
        }

        [Fact]
        public void Une_pile_mise_en_vente_en_entier_quitte_le_sac_par_ium()
        {
            byte[] trame = Server.Ajouts.Hdv.GestesHdv.ResteDuSac(42, 0);
            Assert.NotNull(ConnectionProtocol.ReadPayload(trame, Op.Ium));
            Assert.Null(ConnectionProtocol.ReadPayload(trame, Op.Ivj));
        }
    }
}
