using System;
using System.IO;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.CoffreGuilde;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Suite de D1b-99 (coffres, 21/11 soir) : la part retirée du coffre de guilde ou d'un coffre de maison rejoint la
    /// pile identique du sac (même objet, mêmes effets), comme la banque (<see cref="RegroupementPiles.DansLeSac"/>) ;
    /// le jeu reçoit le total de la pile en <c>ivj</c>, jamais le reste en <c>iua</c> (qui l'ajouterait à la case).
    /// Un test par coffre.
    /// </summary>
    public sealed class CoffresPilesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "d1b99-coffres-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 8_000_000;
        private const long Alice = 101, Bob = 201, Guilde = 7;
        private const int Ble = 289;

        public CoffresPilesTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            Sql(@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                  CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                      Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                  INSERT INTO Characters VALUES (101, 11, 1000), (201, 22, 500);
                  INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                      (101, 2, 289, 10, 63, '[]');");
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

        private long Valeur(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return Convert.ToInt64(t.ExecuteScalar());
        }

        private long LignesDeBle(long perso) => Valeur($"SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = {perso} AND Gid = {Ble}");

        /// <summary>uid et quantité d'un ivj : { f3 { f2 uid, f3 quantité } } (pas d'iua).</summary>
        private static (long Uid, int Quantite) Ivj(byte[] trame)
        {
            Assert.Null(ConnectionProtocol.ReadPayload(trame, Op.Iua));
            byte[]? ivj = ConnectionProtocol.ReadPayload(trame, Op.Ivj);
            Assert.NotNull(ivj);
            var f3 = ProtoMessage.Parse(ProtoMessage.Parse(ivj!).Fields.Single(f => f.FieldNumber == 3).BytesValue).Fields;
            return ((long)f3.Single(f => f.FieldNumber == 2).VarIntValue, (int)f3.Single(f => f.FieldNumber == 3).VarIntValue);
        }

        [Fact]
        public void Le_retrait_du_coffre_de_guilde_rejoint_la_pile_du_sac_et_part_en_ivj()
        {
            var s = StockCoffreGuilde.Creer(_connexion);
            s.UidNeuf = () => ++_uid;
            var (d, _) = s.Deposer(Guilde, 1, Alice, "Alice", 2, 4, 100);           // 6 restent dans le sac
            Assert.Equal(6L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 2"));

            using (SessionContext.Push(GameSession.SinSocket()))
            {
                Equipment.Add(2, Ble, 6, Equipment.Bag, "[]");                       // ce que le jeu affiche
                var (m, refus, sac) = s.Retirer(Guilde, 1, Alice, "Alice", d.Arrive, 1, regrouper: true);   // une part
                Assert.Equal(StockCoffreGuilde.Refus.Aucun, refus);
                Assert.True(sac!.Regroupe);
                Assert.Equal(2L, m.Arrive);
                Assert.Equal(7, sac.Total);
                Assert.Equal((2L, 7), Ivj(RegroupementPiles.Suivre(sac, Ble, m.Quantite, "[]")));
                Assert.Equal(7, Equipment.ByUid(2)!.Quantity);
            }

            var (tout, _, reste) = s.Retirer(Guilde, 1, Alice, "Alice", d.Arrive, 0, regrouper: true); // le reste
            Assert.Equal(2L, tout.Arrive);
            Assert.Equal(10, reste!.Total);
            Assert.Equal(1L, LignesDeBle(Alice));
            Assert.Null(s.Objet(Guilde, d.Arrive));

            // Sans pile identique dans le sac (Bob n'a pas de blé) : une ligne neuve, en iua.
            var (d2, _) = s.Deposer(Guilde, 1, Alice, "Alice", 2, 3, 100);
            using (SessionContext.Push(GameSession.SinSocket()))
            {
                var (m2, _, neuf) = s.Retirer(Guilde, 1, Bob, "Bob", d2.Arrive, 0, regrouper: true);
                Assert.False(neuf!.Regroupe);
                Assert.NotNull(ConnectionProtocol.ReadPayload(RegroupementPiles.Suivre(neuf, Ble, m2.Quantite, "[]"), Op.Iua));
            }
            Assert.Equal(1L, LignesDeBle(Bob));

            // L'ancienne forme (sans regroupement) garde une ligne neuve.
            var (d3, _) = s.Deposer(Guilde, 1, Alice, "Alice", 2, 2, 100);
            var (m3, _) = s.Retirer(Guilde, 1, Alice, "Alice", d3.Arrive, 0);
            Assert.NotEqual(2L, m3.Arrive);
            Assert.Equal(2L, LignesDeBle(Alice));
        }

        [Fact]
        public void Le_retrait_d_un_coffre_de_maison_rejoint_la_pile_du_sac_et_part_en_ivj()
        {
            var st = StockMaisons.Creer(_connexion);
            st.UidNeuf = () => ++_uid;
            var maison = st.Obtenir(990001, 4242);
            long part = st.Deposer(maison.Instance, Alice, 2, 4);                   // 6 restent dans le sac
            Assert.NotEqual(0L, part);
            Assert.Equal(6, st.DansLeSac(Alice, 2)!.Quantite);

            using (SessionContext.Push(GameSession.SinSocket()))
            {
                Equipment.Add(2, Ble, 6, Equipment.Bag, "[]");
                var a = st.Retirer(maison.Instance, Alice, part, 1, regrouper: true)!;  // une part
                Assert.True(a.Regroupe);
                Assert.Equal(2L, a.Uid);
                Assert.Equal(7, a.Total);
                Assert.Equal((2L, 7), Ivj(RegroupementPiles.Suivre(a, Ble, 1, "[]")));
                Assert.Equal(7, Equipment.ByUid(2)!.Quantity);
            }

            var tout = st.Retirer(maison.Instance, Alice, part, 0, regrouper: true)!;  // le reste
            Assert.Equal(2L, tout.Uid);
            Assert.Equal(10, tout.Total);
            Assert.Equal(1L, LignesDeBle(Alice));
            Assert.Empty(st.Coffre(maison.Instance));

            // Effets différents : pas la même pile, une ligne neuve.
            long autre = st.Deposer(maison.Instance, Alice, 2, 3);
            Sql($"UPDATE MaisonCoffreObjets SET Effets = '[[118,25,0,0]]' WHERE Uid = {autre};");
            var neuf = st.Retirer(maison.Instance, Alice, autre, 0, regrouper: true)!;
            Assert.False(neuf.Regroupe);
            Assert.Equal(2L, LignesDeBle(Alice));

            // L'ancienne forme (sans regroupement) garde une ligne neuve.
            long encore = st.Deposer(maison.Instance, Alice, 2, 2);
            Assert.NotEqual(2L, st.Retirer(maison.Instance, Alice, encore, 0));
            Assert.Equal(3L, LignesDeBle(Alice));
        }
    }
}
