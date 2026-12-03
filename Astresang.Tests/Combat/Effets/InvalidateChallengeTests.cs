using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 2877, ACTION_FIGHT_INVALIDATE_CHALLENGE: the challenge in the value fails (D1a-17).
    /// </summary>
    /// <remarks>
    /// The engine leaves it on the fight and the watcher breaks it at the next turn end; nothing
    /// goes to the panel, where it was an unknown row with no text.
    /// </remarks>
    public class InvalidateChallengeTests
    {
        private static Fighter Monster(long id, int cell) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            IsMonster = true, MonsterId = 4000,
        };

        [Fact]
        public void The_challenge_in_the_value_is_left_to_break()
        {
            var fight = new FightInstance(1, 1);
            var boss = Monster(-1, 300);
            fight.AddOpponent(boss);

            var outcomes = EffectEngine.ResolveEffects(fight, boss, 16873, 1, boss, EffectEngine.AlLanzar,
                fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.InvalidaElReto, Value = 451, TargetMask = "a,A", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Empty(outcomes);
            Assert.Contains(451, fight.ChallengesInvalidated);
        }

        [Fact]
        public void A_caster_condition_keeps_it_from_firing()
        {
            var fight = new FightInstance(1, 1);
            var boss = Monster(-1, 300);
            boss.MonsterId = 6233;
            fight.AddOpponent(boss);

            // "*f6233": not when the caster is template 6233.
            EffectEngine.ResolveEffects(fight, boss, 16873, 1, boss, EffectEngine.AlLanzar,
                fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.InvalidaElReto, Value = 451, TargetMask = "a,A,*f6233", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Empty(fight.ChallengesInvalidated);
        }

        [Fact]
        public void It_is_on_the_engine_list()
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(EffectEngine.InvalidaElReto, 0, 3));
    }
}
