using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 1040 "#1 a #2 escudo" on a sheet by itself: a flat shield worth its dice (D1a-17).
    /// </summary>
    /// <remarks>
    /// It was only the drawing of 1020/1039, so the 99 rows that carry it alone -- Malléfisk's
    /// 4047, Phossile's 3535, Torkélonia's, Servitude's -- went to the panel and shielded nobody.
    /// </remarks>
    public class StandaloneShieldTests
    {
        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3,
        };

        [Fact]
        public void A_lone_1040_shields_its_dice_in_points()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            fight.AddOpponent(boss);

            var outcomes = EffectEngine.ResolveEffects(fight, boss, 3535, 1, boss, EffectEngine.AlLanzar,
                fight.RoundNumber,
                new[] { new SpellEffect { EffectId = 1040, DiceNum = 500, TargetMask = "c", Duration = 1, Triggers = "I" } },
                aimedCell: boss.CellId);

            var shield = Assert.Single(outcomes);
            Assert.Equal(500, shield.Escudo);
            Assert.Equal(500, boss.PuntosDeEscudo);
            Assert.False(shield.SoloParaElPanel);
            // Drawn as the shield rows of 1020/1039 are: 1040 with the points on the die.
            Assert.Equal(EffectEngine.ShieldPanelEffect, shield.Efecto.EffectId);
            Assert.Equal(500, shield.Efecto.DiceNum);
            Assert.Equal(EffectEngine.ShieldPanelEffect, shield.Buff.EffectId);
        }

        [Fact]
        public void A_ranged_1040_rolls_inside_its_dice()
        {
            for (int i = 0; i < 20; i++)
            {
                var fight = new FightInstance(1, 1);
                var boss = Fighter(-1, 1, 300);
                fight.AddOpponent(boss);

                EffectEngine.ResolveEffects(fight, boss, 1, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                    new[] { new SpellEffect { EffectId = 1040, DiceNum = 100, DiceSide = 200, TargetMask = "c", Duration = 1, Triggers = "I" } },
                    aimedCell: boss.CellId);

                Assert.InRange(boss.PuntosDeEscudo, 100, 200);
            }
        }

        [Fact]
        public void The_shield_of_a_1040_eats_the_blow_and_goes_with_its_round()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            fight.AddOpponent(boss);

            EffectEngine.ResolveEffects(fight, boss, 1, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = 1040, DiceNum = 300, TargetMask = "c", Duration = 1, Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Equal(0, boss.PasarPorElEscudo(200));
            Assert.Equal(100, boss.PuntosDeEscudo);
            // With its row still on him the shield holds its last round; the row gone, it goes.
            boss.CaducarElEscudo(fight.RoundNumber + 1);
            Assert.Equal(100, boss.PuntosDeEscudo);
            boss.Buffs.Barrer(fight.RoundNumber + 1);
            boss.CaducarElEscudo(fight.RoundNumber + 1);
            Assert.Equal(0, boss.PuntosDeEscudo);
        }

        [Fact]
        public void A_1040_is_on_the_engine_list()
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(1040, 0, 0));
    }
}
