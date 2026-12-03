using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120, famille de la correction 1 des donjons : qui quitte un combat depuis l'écran des
    /// personnages emporte ses invocations, sinon elles seules tiennent son camp debout.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class DepartAvecDesInvocationsTests : IDisposable
    {
        private const long Partant = 990_120_011, Allie = 990_120_012;

        private readonly TcpClient[] _bouts = new TcpClient[4];
        private readonly GameSession _duPartant, _deLAllie;

        public DepartAvecDesInvocationsTests()
        {
            _duPartant = Session(0, Partant, 990_121);
            _deLAllie = Session(2, Allie, 990_122);
            Assert.True(SessionRegistry.Register(_deLAllie));
        }

        private GameSession Session(int place, long personnage, int compte)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            _bouts[place] = new TcpClient();
            _bouts[place].Connect((IPEndPoint)ecoute.LocalEndpoint);
            _bouts[place + 1] = ecoute.AcceptTcpClient();
            ecoute.Stop();
            var session = new GameSession(_bouts[place + 1].GetStream());
            session.BindAccount(compte, 1);
            session.State.CharacterId = personnage;
            session.EnterWorld();
            return session;
        }

        public void Dispose()
        {
            SessionRegistry.Unregister(_deLAllie);
            foreach (var bout in _bouts) bout.Dispose();
        }

        [Fact]
        public async Task Celui_qui_part_depuis_l_ecran_emporte_ses_invocations()
        {
            var fight = new FightInstance(990_121, 1000);
            var partant = new Fighter { Id = Partant, CellId = 300, MaxHP = 1000, CurrentHP = 1000 };
            fight.AddPlayer(partant);
            fight.AddPlayer(new Fighter { Id = Allie, CellId = 310, MaxHP = 1000, CurrentHP = 1000 });
            fight.AddOpponent(new Fighter { Id = -1, CellId = 330, IsMonster = true, MaxHP = 1000, CurrentHP = 1000 });
            fight.StartFight();
            var invocation = new Fighter { Id = -2, CellId = 320, IsMonster = true, MaxHP = 100, CurrentHP = 100 };
            fight.Invocar(invocation, partant);

            using (SessionContext.Push(_duPartant))
                await FightHandler.AbandonFromOutsideAsync(fight, Partant);
            fight.CancelTurnTimer();

            Assert.False(partant.IsAlive);
            Assert.False(invocation.IsAlive);
        }
    }
}
