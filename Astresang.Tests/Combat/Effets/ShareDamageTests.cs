using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 1061, ACTION_CHARACTER_SHARE_DAMAGES, under D: the blow is split between the allies that
    /// hold the same spell (D1a-17).
    /// </summary>
    public class ShareDamageTests
    {
        private const int Spell = 2981;

        private static Fighter Monster(long id, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            IsMonster = true, MonsterId = 4000,
        };

        private static readonly SpellEffect Row =
            new() { EffectId = EffectEngine.ReparteElDano, TargetMask = "a", Triggers = "D" };

        [Fact]
        public void The_blow_is_split_between_the_three_that_share_it()
        {
            var fight = new FightInstance(1, 1);
            var hit = Monster(-1, 300);
            var second = Monster(-2, 320);
            var third = Monster(-3, 340);
            var outsider = Monster(-4, 360);
            fight.AddOpponent(hit); fight.AddOpponent(second); fight.AddOpponent(third); fight.AddOpponent(outsider);
            foreach (var m in new[] { hit, second, third })
                m.Buffs.ArmarFilas(Spell, 1, -1, hit.Id, fight.RoundNumber, new[] { 0 });

            // The blow has landed: 300 off the one hit, then D goes off with it.
            hit.TakeDamage(300);
            fight.DanoDelDisparo = 300;
            var outcomes = EffectEngine.ResolveEffects(fight, hit, Spell, 1, hit, EffectEngine.AlRecibirDano,
                fight.RoundNumber, new[] { Row }, aimedCell: hit.CellId, soloAlObjetivo: true);

            // He keeps his third and gets the rest back; the other two lose their third each.
            Assert.Equal(900, hit.CurrentHP);
            var back = Assert.Single(outcomes, o => o.Cura > 0);
            Assert.Equal(200, back.Cura);
            Assert.Equal(100, outcomes.Single(o => o.Sobre == second).VidaQueSeVa);
            Assert.Equal(100, outcomes.Single(o => o.Sobre == third).VidaQueSeVa);
            Assert.DoesNotContain(outcomes, o => o.Sobre == outsider);
        }

        [Fact]
        public void Alone_with_the_spell_nothing_is_shared()
        {
            var fight = new FightInstance(1, 1);
            var hit = Monster(-1, 300);
            var other = Monster(-2, 320);
            fight.AddOpponent(hit); fight.AddOpponent(other);
            hit.Buffs.ArmarFilas(Spell, 1, -1, hit.Id, fight.RoundNumber, new[] { 0 });

            hit.TakeDamage(300);
            fight.DanoDelDisparo = 300;
            var outcomes = EffectEngine.ResolveEffects(fight, hit, Spell, 1, hit, EffectEngine.AlRecibirDano,
                fight.RoundNumber, new[] { Row }, aimedCell: hit.CellId, soloAlObjetivo: true);

            Assert.Empty(outcomes);
            Assert.Equal(700, hit.CurrentHP);
        }

        [Fact]
        public void An_attitude_shares_as_well()
        {
            var fight = new FightInstance(1, 1);
            var hit = Monster(-1, 300);
            var boss = Monster(-2, 320);
            fight.AddOpponent(hit); fight.AddOpponent(boss);
            hit.Buffs.PonerActitud(Spell);
            boss.Buffs.PonerActitud(Spell);

            hit.TakeDamage(301);
            fight.DanoDelDisparo = 301;
            var outcomes = EffectEngine.ResolveEffects(fight, hit, Spell, 1, hit, EffectEngine.AlRecibirDano,
                fight.RoundNumber, new[] { Row }, aimedCell: hit.CellId, soloAlObjetivo: true);

            Assert.Equal(150, outcomes.Single(o => o.Sobre == boss).VidaQueSeVa);
            Assert.Equal(151, outcomes.Single(o => o.Sobre == hit).Cura);
        }

        [Fact]
        public void It_is_on_the_engine_list()
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(EffectEngine.ReparteElDano, 0, 2));
    }
}
