using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 1048, « -N% PdV » : sur les PV qui restent, pas sur le maximum (D1a-33). Pinsecte, « retire 50 %
    /// des PV actuels » : sur le maximum, deux lancers du même tour tuaient n'importe qui.
    /// </summary>
    public class PourcentageDeVieTests
    {
        private static int CeQuiSeVa(Fighter lanceur, Fighter cible, FightInstance fight, int pourcent)
        {
            var outcomes = EffectEngine.ResolveEffects(fight, lanceur, 4748, 1, cible, EffectEngine.AlLanzar,
                fight.RoundNumber,
                new[] { new SpellEffect { EffectId = 1048, DiceNum = pourcent, TargetMask = "A", Triggers = "I" } },
                aimedCell: cible.CellId);
            return Assert.Single(outcomes).VidaQueSeVa;
        }

        [Theory]
        [InlineData(1000, 1000, 50, 500)]
        [InlineData(1000, 500, 50, 250)]
        [InlineData(30_000_000, 15_000_000, 50, 7_500_000)]
        [InlineData(1000, 1, 50, 1)]
        public void Le_pourcentage_porte_sur_les_PV_qui_restent(int max, int restants, int pourcent, int attendu)
        {
            var fight = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = -1, TeamId = 1, CellId = 300, MaxHP = 1000, CurrentHP = 1000, Level = 100 };
            var cible = new Fighter { Id = 10, TeamId = 0, CellId = 301, MaxHP = max, CurrentHP = restants, Level = 100 };
            fight.AddOpponent(lanceur);
            fight.AddPlayer(cible);

            Assert.Equal(attendu, CeQuiSeVa(lanceur, cible, fight, pourcent));
        }

        [Fact]
        public void Deux_Pinsecte_ne_tuent_pas()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = -1, TeamId = 1, CellId = 300, MaxHP = 1000, CurrentHP = 1000, Level = 100 };
            var cible = new Fighter { Id = 10, TeamId = 0, CellId = 301, MaxHP = 1000, CurrentHP = 1000, Level = 100 };
            fight.AddOpponent(lanceur);
            fight.AddPlayer(cible);

            cible.CurrentHP -= CeQuiSeVa(lanceur, cible, fight, 50);
            cible.CurrentHP -= CeQuiSeVa(lanceur, cible, fight, 50);

            Assert.Equal(250, cible.CurrentHP);
        }

        [Fact]
        public void Cent_pour_cent_tue_encore()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = -1, TeamId = 1, CellId = 300, MaxHP = 1000, CurrentHP = 1000, Level = 100 };
            var cible = new Fighter { Id = 10, TeamId = 0, CellId = 301, MaxHP = 1000, CurrentHP = 640, Level = 100 };
            fight.AddOpponent(lanceur);
            fight.AddPlayer(cible);

            Assert.Equal(640, CeQuiSeVa(lanceur, cible, fight, 100));
        }
    }
}
