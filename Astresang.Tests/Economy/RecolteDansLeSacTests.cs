using System;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-202 (vérifications finales, geste 6) : une récolte d'une ressource absente du sac s'écrivait en
    /// base sans entrer dans le sac en mémoire (<see cref="Equipment"/>) : le jeu ne la montrait pas et l'atelier
    /// disait « ingrédient manquant » jusqu'à la reconnexion. Elle suit maintenant la forme commune
    /// (<c>PilesAffichees.Suivre</c>), comme le butin : ligne neuve en <c>iua</c>, pile qui grandit en <c>ivj</c>.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class RecolteDansLeSacTests : IDisposable
    {
        private const long Perso = 9_202_000_001;
        private const int Ble = 289;

        public RecolteDansLeSacTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"DELETE FROM CharacterItems WHERE CharacterId = {Perso};";
            cmd.ExecuteNonQuery();
        }

        private static IDisposable Session()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(9_202_000, 1);
            s.State.CharacterId = Perso;
            return SessionContext.Push(s);
        }

        [Fact]
        public void Une_premiere_recolte_entre_dans_le_sac_en_memoire_et_part_en_iua()
        {
            using (Session())
            {
                var messages = GatheringHandler.EntrerAuSac(Perso, Ble, 4);

                var ligne = GameState.GetInventoryCopy().SingleOrDefault(i => i.ItemId == Ble);
                Assert.NotNull(ligne);
                Assert.Equal(4, ligne!.Quantity);
                Assert.Equal(4, Equipment.ByUid(ligne.Uid)!.Quantity);
                Assert.NotNull(ConnectionProtocol.ReadPayload(messages.Single(), Op.Iua));
            }
        }

        [Fact]
        public void Une_deuxieme_recolte_fait_grandir_la_pile_affichee_en_ivj()
        {
            using (Session())
            {
                GatheringHandler.EntrerAuSac(Perso, Ble, 4);
                var messages = GatheringHandler.EntrerAuSac(Perso, Ble, 3);

                var ligne = GameState.GetInventoryCopy().Single(i => i.ItemId == Ble);
                Assert.Equal(7, ligne.Quantity);
                Assert.Equal(7, Equipment.ByUid(ligne.Uid)!.Quantity);
                Assert.Null(ConnectionProtocol.ReadPayload(messages.Single(), Op.Iua));
                Assert.NotNull(ConnectionProtocol.ReadPayload(messages.Single(), Op.Ivj));
            }
        }
    }
}
