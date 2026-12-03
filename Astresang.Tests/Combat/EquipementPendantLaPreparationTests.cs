using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120, point vu dans le code par D1b-134 : l'équipement change pendant la préparation (il n'est
    /// refusé qu'une fois le combat commencé), et le combattant gardait celui de la création du combat, quand
    /// la prospection de fin lit l'équipement du moment.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class EquipementPendantLaPreparationTests : IDisposable
    {
        private const long Joueur = 990_120_001, Objet = 990_120_101;
        private const int Vitalite = 125, Force = 118, PA = 111, Initiative = 174, Puissance = 138;
        private const int Emplacement = 6;

        private readonly TcpClient _client = new();
        private readonly TcpClient _serveur;
        private readonly GameSession _session;

        public EquipementPendantLaPreparationTests()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            _client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            _serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _session = new GameSession(_serveur.GetStream());
            _session.BindAccount(990_120, 1);
            _session.State.CharacterId = Joueur;
            _session.State.CharacterLevel = 200;
            _session.EnterWorld();
            Assert.True(SessionRegistry.Register(_session));
        }

        public void Dispose()
        {
            SessionRegistry.Unregister(_session);
            _serveur.Dispose();
            _client.Dispose();
        }

        private static void Porter(int position, params (int Effet, int Combien)[] effets)
            => Equipment.RememberWorn(Objet, position,
                effets.Select(e => new Equipment.ItemEffect(e.Effet, e.Combien, 0, 0)).ToList());

        private (FightInstance Fight, Fighter Cree) Preparation(params (int, int)[] dejaPorte)
        {
            using (SessionContext.Push(_session))
            {
                if (dejaPorte.Length > 0) Porter(Emplacement, dejaPorte);
                var fight = new FightInstance(990_120, 1000);
                var combattant = FightHandler.BuildPlayerFighter(fight);
                fight.AddPlayer(combattant);
                combattant.CellId = 300;
                fight.AddOpponent(new Fighter
                {
                    Id = -1, TeamId = 1, CellId = 330, IsMonster = true, MaxHP = 100, CurrentHP = 100, Initiative = 4000,
                });
                fight.UpdateTurnOrder();
                return (fight, combattant);
            }
        }

        /// <summary>La fin du temps de préparation : le combat part pour tout le monde.</summary>
        private async Task Partir(FightInstance fight)
        {
            using (SessionContext.Push(_session))
            {
                var depart = typeof(FightHandler).GetMethod("VencerLaColocacionAsync",
                    BindingFlags.NonPublic | BindingFlags.Static)!;
                await (Task)depart.Invoke(null, new object[] { fight })!;
            }
            Assert.Equal(FightState.Ongoing, fight.State);
        }

        [Fact]
        public async Task Un_objet_mis_pendant_la_preparation_compte_dans_le_combat()
        {
            var (fight, avant) = Preparation();
            int vie = avant.MaxHP, pa = avant.MaxAP, force = avant.Strength, puissance = avant.Power;

            using (SessionContext.Push(_session))
                Porter(Emplacement, (Vitalite, 500), (PA, 1), (Force, 300), (Puissance, 80));
            await Partir(fight);

            var apres = fight.Buscar(Joueur)!;
            Assert.Equal((vie + 500, pa + 1, force + 300, puissance + 80),
                         (apres.MaxHP, apres.MaxAP, apres.Strength, apres.Power));
            Assert.Equal((apres.MaxHP, apres.MaxAP), (apres.CurrentHP, apres.CurrentAP));
        }

        [Fact]
        public async Task Un_objet_retire_pendant_la_preparation_ne_compte_plus()
        {
            var (fight, avant) = Preparation((Vitalite, 500), (PA, 1), (Force, 300));
            int vie = avant.MaxHP, pa = avant.MaxAP, force = avant.Strength;

            using (SessionContext.Push(_session))
                Porter(EquipmentHandler.Bag, (Vitalite, 500), (PA, 1), (Force, 300));
            await Partir(fight);

            var apres = fight.Buscar(Joueur)!;
            Assert.Equal((vie - 500, pa - 1, force - 300), (apres.MaxHP, apres.MaxAP, apres.Strength));
        }

        [Fact]
        public async Task L_ordre_des_tours_suit_la_nouvelle_initiative_et_la_case_choisie_reste()
        {
            var (fight, avant) = Preparation();
            Assert.Equal(-1, fight.TurnOrder[0].Id);
            avant.CellId = 271;

            using (SessionContext.Push(_session))
                Porter(Emplacement, (Initiative, 9000));
            await Partir(fight);

            var apres = fight.Buscar(Joueur)!;
            Assert.Equal((Joueur, 271), (fight.TurnOrder[0].Id, apres.CellId));
            Assert.Same(apres, fight.TurnOrder[0]);
        }
    }
}
