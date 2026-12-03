using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The Breuil's herd (31053) shares a blow only with the bearers within 3 cells (BRE-05): its
    /// Monture shared every blow with the whole board, never died and the
    /// Vénérable never woke up (D1b-233). Every other spell stays the whole board.
    /// </summary>
    public class PartageALaPorteeTests
    {
        private const int Spell = 31053;
        private const int Centre = 300;

        private static Fighter Monster(long id, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            IsMonster = true, MonsterId = 4000,
        };

        private static readonly SpellEffect Row =
            new() { EffectId = EffectEngine.ReparteElDano, TargetMask = "a", Triggers = "D", Forma = 'C', Tamano = 3 };

        private static int CellAt(int min, int max)
            => Enumerable.Range(0, 560).First(c => c != Centre
                   && MapGeometry.Distance(Centre, c) >= min && MapGeometry.Distance(Centre, c) <= max);

        private static (FightInstance, Fighter hit, Fighter near, Fighter far) Board(int spell = Spell)
        {
            var fight = new FightInstance(1, 1);
            var hit = Monster(-1, Centre);
            var near = Monster(-2, CellAt(1, 3));
            var far = Monster(-3, CellAt(6, 10));
            fight.AddOpponent(hit); fight.AddOpponent(near); fight.AddOpponent(far);
            foreach (var m in new[] { hit, near, far })
                m.Buffs.ArmarFilas(spell, 1, -1, m.Id, fight.RoundNumber, new[] { 0 });
            return (fight, hit, near, far);
        }

        [Fact]
        public void A_blow_is_shared_only_with_the_bearers_within_three_cells()
        {
            var (fight, hit, near, far) = Board();
            hit.TakeDamage(300);
            fight.DanoDelDisparo = 300;
            var outcomes = EffectEngine.ResolveEffects(fight, hit, Spell, 1, hit, EffectEngine.AlRecibirDano,
                fight.RoundNumber, new[] { Row }, aimedCell: hit.CellId, soloAlObjetivo: true);

            Assert.Equal(150, outcomes.Single(o => o.Sobre == near).VidaQueSeVa);
            Assert.Equal(150, outcomes.Single(o => o.Sobre == hit).Cura);
            Assert.DoesNotContain(outcomes, o => o.Sobre == far);
            Assert.Equal(1000, far.CurrentHP);
        }

        [Fact]
        public void Any_other_spell_still_shares_with_the_whole_board()
        {
            const int other = 2981;
            var (fight, hit, near, far) = Board(other);
            hit.TakeDamage(300);
            fight.DanoDelDisparo = 300;
            var outcomes = EffectEngine.ResolveEffects(fight, hit, other, 1, hit, EffectEngine.AlRecibirDano,
                fight.RoundNumber, new[] { Row }, aimedCell: hit.CellId, soloAlObjetivo: true);

            Assert.Equal(100, outcomes.Single(o => o.Sobre == near).VidaQueSeVa);
            Assert.Equal(100, outcomes.Single(o => o.Sobre == far).VidaQueSeVa);
        }

        [Fact]
        public void The_blow_that_would_kill_is_shared_within_three_cells_too()
        {
            var (fight, hit, near, far) = Board();
            var reparten = EffectEngine.RepartenElGolpe(fight, hit, fight.RoundNumber, (h, g) => new[] { Row });

            Assert.Equal(new[] { hit, near }, reparten);
        }

        [Fact]
        public void Only_the_herd_of_the_Breuil_is_limited()
        {
            var hit = Monster(-1, Centre);
            var near = Monster(-2, CellAt(3, 3));
            var far = Monster(-3, CellAt(4, 10));
            Assert.True(EffectEngine.AlAlcanceDelReparto(Spell, hit, near));
            Assert.False(EffectEngine.AlAlcanceDelReparto(Spell, hit, far));
            Assert.True(EffectEngine.AlAlcanceDelReparto(2981, hit, far));
        }
    }
}
