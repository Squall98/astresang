using System.Collections.Generic;
using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// La prise de contrôle d'un monstre par la ligne 2027 (étape D1b-44) : les Bras de Kabahal,
    /// contrôlés par le joueur qui a lancé « Unión Peligrosa », et rendus à Kabahal quand la ligne
    /// tombe.
    /// </summary>
    public class ControleTests
    {
        private const int BrasDuBoss = 6689;

        private static Fighter Joueur(long id, int cell) => new()
        {
            Id = id, TeamId = 0, CellId = cell, MaxHP = 500, CurrentHP = 500,
        };

        private static Fighter Monstre(long id, int template, int cell, long invocateur = 0) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MaxHP = 500, CurrentHP = 500,
            IsMonster = true, MonsterId = template, Invocador = invocateur,
        };

        private static int _numero;

        private static void LigneDeControle(Fighter sur, long lanceur)
            => sur.Buffs.Poner(new Buff { EffectId = FightHandler.PrendLeControle, Quien = lanceur, HechizoOrigen = 19806,
                                          CaducaEnRonda = -1 }, () => ++_numero);

        private static (FightInstance, Fighter kabahal, Fighter bras, Fighter loin, Fighter pres) Combat()
        {
            var fight = new FightInstance(1, 1);
            var loin = Joueur(10, 400);
            var pres = Joueur(11, 100);
            var kabahal = Monstre(-1, 6654, 300);
            var bras = Monstre(-2, BrasDuBoss, 101, invocateur: -1);
            fight.AddPlayer(loin);
            fight.AddPlayer(pres);
            fight.AddMonster(kabahal);
            fight.AddMonster(bras);
            return (fight, kabahal, bras, loin, pres);
        }

        [Fact]
        public void The_player_who_cast_the_control_takes_the_arm_not_the_nearest()
        {
            var (fight, _, bras, loin, _) = Combat();
            LigneDeControle(bras, lanceur: loin.Id);

            Assert.True(FightHandler.EstSousControle(bras));
            var qui = FightHandler.DonnerLeControle(fight, bras, _ => true);

            Assert.Same(loin, qui);
            Assert.Equal(loin.Id, bras.Invocador);
        }

        [Fact]
        public void A_caster_who_is_not_connected_hands_it_to_the_nearest_player()
        {
            var (fight, _, bras, loin, pres) = Combat();
            LigneDeControle(bras, lanceur: loin.Id);

            var qui = FightHandler.DonnerLeControle(fight, bras, id => id != loin.Id);

            Assert.Same(pres, qui);
        }

        [Fact]
        public void When_the_row_falls_the_arm_goes_back_to_its_summoner()
        {
            var (fight, kabahal, bras, loin, _) = Combat();
            LigneDeControle(bras, lanceur: loin.Id);
            FightHandler.DonnerLeControle(fight, bras, _ => true);

            bras.Buffs.QuitarDelHechizo(19806);
            Assert.False(FightHandler.EstSousControle(bras));
            Assert.Null(FightHandler.DonnerLeControle(fight, bras, _ => true));

            Assert.Equal(kabahal.Id, bras.Invocador);
        }

        [Fact]
        public void A_monster_without_the_row_is_left_alone()
        {
            var (fight, kabahal, bras, _, _) = Combat();

            Assert.False(FightHandler.EstSousControle(bras));
            Assert.Null(FightHandler.DonnerLeControle(fight, bras, _ => true));
            Assert.Equal(kabahal.Id, bras.Invocador);
        }

        [Fact]
        public void A_players_own_summon_is_never_taken()
        {
            var fight = new FightInstance(1, 1);
            var osa = Joueur(10, 100);
            var autre = Joueur(11, 102);
            var bete = Monstre(-2, 36, 101, invocateur: osa.Id);
            bete.TeamId = 0;
            fight.AddPlayer(osa);
            fight.AddPlayer(autre);
            fight.AddPlayer(bete);
            LigneDeControle(bete, lanceur: autre.Id);

            Assert.Null(FightHandler.DonnerLeControle(fight, bete, _ => true));
            Assert.Equal(osa.Id, bete.Invocador);
        }
    }
}
