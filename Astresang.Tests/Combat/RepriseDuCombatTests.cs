using System;
using System.Linq;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>Le jxu qui rend son interface à qui rouvre son jeu en combat (étape D1b-128).</summary>
    public class RepriseDuCombatTests
    {
        private const long Joueur = 4242;

        private static FightInstance Combat()
        {
            var fight = new FightInstance(9001, 100, 100);
            fight.AddPlayer(new Fighter { Id = Joueur, MaxHP = 50, CurrentHP = 50 });
            return fight;
        }

        private static ProtoField[] Champs(byte[] corps, int numero)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == numero).ToArray();

        private static byte[] Seul(byte[] corps, int numero) => Champs(corps, numero).Single().BytesValue;

        private static long Nombre(byte[] corps, int numero) => (long)Champs(corps, numero).Single().VarIntValue;

        [Fact]
        public void Au_placement_l_etat_du_joueur_est_la_et_la_ronde_absente()
        {
            byte[] jxu = RepriseDuCombat.Construire(Combat(), Joueur);

            Assert.Empty(Champs(jxu, 4));
            Assert.Equal(Joueur, Nombre(Seul(Seul(jxu, 6), 4), 2));
        }

        [Fact]
        public void En_cours_la_ronde_le_debut_et_les_recharges_partent()
        {
            var fight = Combat();
            fight.StartFight();
            fight.Todos.First(f => f.Id == Joueur).Recarga[12907] = 2;

            byte[] jxu = RepriseDuCombat.Construire(fight, Joueur);

            Assert.Equal(fight.RoundNumber, Nombre(jxu, 4));
            Assert.Equal(new DateTimeOffset(fight.StartedAt).ToUnixTimeSeconds(), Nombre(jxu, 5));
            byte[] recharge = Seul(Seul(Seul(jxu, 6), 4), 7);
            Assert.Equal(12907, Nombre(recharge, 1));
            Assert.Equal(2, Nombre(recharge, 2));
        }

        [Fact]
        public void Sans_combattant_a_soi_le_champ_6_reste_present_car_le_jeu_le_lit_sans_verifier()
        {
            byte[] jxu = RepriseDuCombat.Construire(Combat(), 7);

            Assert.Empty(Seul(jxu, 6));
        }

        [Fact]
        public void Un_glyphe_au_sol_revient_avec_le_corps_de_sa_pose()
        {
            var fight = Combat();
            var glyphe = fight.Poner(new Glifo(Joueur, new[] { 300, 314 }, 111, 3, 5718180,
                                               caducaEnRonda: 0, mascara: "", cuando: Disparo.AlPisar)
                                     { Centro = 300, HechizoQueLoPuso = 222 });

            Assert.Equal(FightProtocol.BuildSpellGlyphBody(Joueur, glyphe.Id, glyphe.Casillas, 300, 111, 222, 3, 5718180).Build(),
                         Seul(RepriseDuCombat.Construire(fight, Joueur), 2));
        }

        [Fact]
        public void Au_retour_le_placement_garde_son_compte_a_rebours()
        {
            var fight = Combat();
            var debut = new DateTime(2026, 11, 22, 17, 0, 0, DateTimeKind.Utc);

            Assert.Equal(450, RepriseDuCombat.DixiemesDePlacement(fight, 450, debut));

            RepriseDuCombat.NoterLePlacement(fight, 45000, debut);

            Assert.Equal(90, RepriseDuCombat.DixiemesDePlacement(fight, 450, debut.AddSeconds(36)));
            Assert.Equal(1, RepriseDuCombat.DixiemesDePlacement(fight, 450, debut.AddSeconds(50)));
        }

        [Fact]
        public void De_retour_sur_la_carte_plus_aucune_reprise_en_attente()
        {
            using var tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            tcp.Start();
            using var client = new System.Net.Sockets.TcpClient();
            client.Connect((System.Net.IPEndPoint)tcp.LocalEndpoint);
            using var serveur = tcp.AcceptTcpClient();
            var session = new GameSession(serveur.GetStream());
            session.State.FightRejoinPending = true;

            using (Astresang.Server.Network.SessionContext.Push(session)) Astresang.Server.Handlers.FightHandler.BackToRoleplayMap();

            Assert.False(session.State.FightRejoinPending);
        }

        [Fact]
        public void Un_piege_parti_ne_revient_pas()
        {
            var fight = Combat();
            fight.Poner(new Glifo(Joueur, new[] { 300 }, 111, 3, 1, caducaEnRonda: 0, mascara: "",
                                  cuando: Disparo.AlPisar)).Gastado = true;

            Assert.Empty(Champs(RepriseDuCombat.Construire(fight, Joueur), 2));
        }
    }
}
