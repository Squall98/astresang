using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 1223, ACTION_FIGHT_SPLASH_FINAL_TAKEN_DAMAGE: a percentage of the blow that set the
    /// trigger off, on whoever the row names (D1a-17).
    /// </summary>
    public class SplashFinalDamageTests
    {
        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
        };

        [Fact]
        public void The_blow_splashes_its_percentage_on_the_enemies_in_the_zone()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var near = Fighter(10, 0, 301);
            var far = Fighter(11, 0, 100);
            fight.AddOpponent(boss); fight.AddPlayer(near); fight.AddPlayer(far);

            fight.DanoDelDisparo = 400;
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 13112, 1, boss, EffectEngine.AlRecibirDano,
                fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.SalpicaElDanoFinal, DiceNum = 30, TargetMask = "A",
                                          Triggers = "D|XD", Forma = 'C', Tamano = 2 } },
                aimedCell: boss.CellId);

            var splash = Assert.Single(outcomes);
            Assert.Equal(near, splash.Sobre);
            Assert.Equal(120, splash.VidaQueSeVa);
        }

        [Fact]
        public void With_no_blow_behind_it_nothing_splashes()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var near = Fighter(10, 0, 301);
            fight.AddOpponent(boss); fight.AddPlayer(near);

            var outcomes = EffectEngine.ResolveEffects(fight, boss, 1, 1, near, EffectEngine.AlLanzar,
                fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.SalpicaElDanoFinal, DiceNum = 50, TargetMask = "A", Triggers = "I" } },
                aimedCell: near.CellId);

            Assert.Empty(outcomes);
        }

        [Fact]
        public void It_is_on_the_engine_list()
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(EffectEngine.SalpicaElDanoFinal, 0, 2));
    }
}
