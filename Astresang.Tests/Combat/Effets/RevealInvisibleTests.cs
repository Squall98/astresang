using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 202, "Desvela las entidades invisibles": the invisibility rows (150) come off (D1a-17).
    /// </summary>
    public class RevealInvisibleTests
    {
        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3,
        };

        private static void Resolve(FightInstance fight, Fighter caster, Fighter target, SpellEffect row)
            => EffectEngine.ResolveEffects(fight, caster, 1, 1, target, EffectEngine.AlLanzar, fight.RoundNumber,
                                           new[] { row }, aimedCell: target.CellId);

        [Fact]
        public void The_invisible_enemy_in_the_zone_is_revealed()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var sram = Fighter(10, 0, 301);
            fight.AddOpponent(boss); fight.AddPlayer(sram);

            Resolve(fight, sram, sram, new SpellEffect { EffectId = EffectSupport.Visibility, TargetMask = "c", Duration = 2, Triggers = "I" });
            Assert.Contains(sram.Buffs.Puestos, b => b.EffectId == EffectSupport.Visibility);
            sram.Buffs.Poner(new Buff { EffectId = 128, Caracteristica = 23, Cuanto = 2, Dispellable = 1, CaducaEnRonda = -1 }, () => 99);

            var outcomes = EffectEngine.ResolveEffects(fight, boss, 1, 1, sram, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.DesvelaLosInvisibles, TargetMask = "A", Triggers = "I" } },
                aimedCell: sram.CellId);

            var revealed = Assert.Single(outcomes);
            Assert.Equal(sram, revealed.Sobre);
            Assert.All(revealed.BuffsQuitados, b => Assert.Equal(EffectSupport.Visibility, b.EffectId));
            Assert.DoesNotContain(sram.Buffs.Puestos, b => b.EffectId == EffectSupport.Visibility);
            // Only the invisibility: the rest stays, it is no dispel.
            Assert.Contains(sram.Buffs.Puestos, b => b.EffectId == 128);
        }

        [Fact]
        public void Nobody_invisible_nothing_happens()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var iop = Fighter(10, 0, 301);
            fight.AddOpponent(boss); fight.AddPlayer(iop);

            var outcomes = EffectEngine.ResolveEffects(fight, boss, 1, 1, iop, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.DesvelaLosInvisibles, TargetMask = "A", Triggers = "I" } },
                aimedCell: iop.CellId);

            Assert.Empty(outcomes);
        }

        [Fact]
        public void It_is_on_the_engine_list()
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(EffectEngine.DesvelaLosInvisibles, 0, 0));
    }
}
