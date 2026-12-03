using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Suites
{
    /// <summary>
    /// D1a-62 : un ordre refait en plein tour (invocation, mort, sortie) ne rouvre pas le tour déjà
    /// confirmé. Avant, le joueur reculait ou avançait d'une place, le serveur croyait qu'un nouveau
    /// tour attendait et la confirmation suivante lui rendait ses PA (rejeu 59 de D1a-59).
    /// </summary>
    public class TourConfirmeTests
    {
        private static Fighter Combattant(long id, int equipe, int initiative) => new()
        {
            Id = id, TeamId = equipe, CellId = 300 + (int)(id < 0 ? -id : id), MaxHP = 1000, CurrentHP = 1000,
            Level = 100, MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = equipe == 1,
            Initiative = initiative,
        };

        /// <summary>Un combat où le monstre joue avant le joueur ; on s'arrête au tour confirmé du joueur.</summary>
        private static (FightInstance Fight, Fighter Joueur, Fighter Boss) AuTourConfirmeDuJoueur()
        {
            var fight = new FightInstance(990620, 1);
            var joueur = Combattant(10, 0, 100);
            var boss = Combattant(-1, 1, 500);
            fight.AddPlayer(joueur);
            fight.AddOpponent(boss);
            fight.StartFight();
            int garde = 0;
            while (fight.CurrentFighter != joueur && garde++ < 10) fight.NextTurn();
            Assert.Same(joueur, fight.CurrentFighter);
            Assert.True(fight.AtenderElTurnoUnaVez(fight.RoundNumber, fight.CurrentTurnIndex));
            Assert.False(fight.TurnAwaitingConfirmation);
            return (fight, joueur, boss);
        }

        [Fact]
        public void Une_invocation_en_plein_tour_ne_rouvre_pas_le_tour_confirme()
        {
            var (fight, joueur, boss) = AuTourConfirmeDuJoueur();
            int placeAvant = fight.CurrentTurnIndex;

            // Le piège du boss fait venir une invocation : elle se range derrière le boss, devant le joueur.
            fight.Invocar(Combattant(-2, 1, 0), boss);

            Assert.Same(joueur, fight.CurrentFighter);
            Assert.NotEqual(placeAvant, fight.CurrentTurnIndex);             // le joueur a bien changé de place
            Assert.False(fight.TurnAwaitingConfirmation);                     // et son tour reste confirmé
            Assert.False(fight.AtenderElTurnoUnaVez(fight.RoundNumber, fight.CurrentTurnIndex));
        }

        [Fact]
        public void Une_mort_ou_une_sortie_en_plein_tour_ne_rouvre_pas_le_tour_confirme()
        {
            var (fight, joueur, boss) = AuTourConfirmeDuJoueur();
            var invoc = Combattant(-2, 1, 0);
            fight.Invocar(invoc, boss);
            int placeAvecInvoc = fight.CurrentTurnIndex;

            invoc.CurrentHP = 0;
            fight.RebuildTurnOrderOnFighterDeath();
            Assert.Same(joueur, fight.CurrentFighter);
            Assert.NotEqual(placeAvecInvoc, fight.CurrentTurnIndex);
            Assert.False(fight.TurnAwaitingConfirmation);

            var autre = Combattant(-3, 1, 0);
            fight.Invocar(autre, boss);
            fight.Quitar(autre);
            Assert.Same(joueur, fight.CurrentFighter);
            Assert.False(fight.TurnAwaitingConfirmation);
        }

        [Fact]
        public void Un_tour_qui_attend_sa_confirmation_l_attend_encore_apres_l_ordre_refait()
        {
            var (fight, _, boss) = AuTourConfirmeDuJoueur();
            fight.NextTurn();                                                 // tour du boss, pas encore confirmé
            Assert.True(fight.TurnAwaitingConfirmation);

            fight.Invocar(Combattant(-2, 1, 0), boss);

            Assert.True(fight.TurnAwaitingConfirmation);
            Assert.True(fight.AtenderElTurnoUnaVez(fight.RoundNumber, fight.CurrentTurnIndex));
        }

        [Fact]
        public void Le_tour_suivant_apres_l_ordre_refait_demande_bien_sa_confirmation()
        {
            var (fight, _, boss) = AuTourConfirmeDuJoueur();
            fight.Invocar(Combattant(-2, 1, 0), boss);
            fight.NextTurn();
            Assert.True(fight.TurnAwaitingConfirmation);
        }
    }
}
