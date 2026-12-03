using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The simple effects of the second boss lot (D1a-18): the heals off a blow (2020, 786), the
    /// plain heal (143), the MP given back (78), the range stolen (320), the fixed dice (781, 782),
    /// the spell immunity (1044) and the damage by the MP left (1012-1016).
    /// </summary>
    public class BossEffectsLot2Tests
    {
        private static Fighter Fighter(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = hp, Level = 100,
            MaxMP = 6, CurrentMP = 6,
        };

        private static (FightInstance Fight, Fighter Boss, Fighter Player) Fight(int bossHp = 1000, int playerHp = 1000)
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300, bossHp);
            var player = Fighter(10, 0, 301, playerHp);
            fight.AddOpponent(boss); fight.AddPlayer(player);
            return (fight, boss, player);
        }

        [Fact]
        public void A_2020_heals_its_share_of_the_blow_behind_it()
        {
            var (fight, boss, player) = Fight(bossHp: 400);
            fight.DanoDelDisparo = 300;
            var outcomes = EffectEngine.ResolveEffects(fight, player, 6795, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.CuraElDanoSufrido, DiceNum = 50, TargetMask = "A", Triggers = "I" } },
                aimedCell: boss.CellId);

            var heal = Assert.Single(outcomes);
            Assert.Equal(boss, heal.Sobre);
            Assert.Equal(150, heal.Cura);
            Assert.Equal(550, boss.CurrentHP);
        }

        [Fact]
        public void With_no_blow_behind_it_a_2020_reads_what_the_caster_took_this_turn()
        {
            var (fight, boss, player) = Fight(bossHp: 400);
            player.DanoRecibidoEnElTurno = 200;
            var outcomes = EffectEngine.ResolveEffects(fight, player, 8625, 2, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.CuraElDanoSufrido, DiceNum = 100, TargetMask = "A", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Equal(200, Assert.Single(outcomes).Cura);
        }

        [Fact]
        public void A_2020_with_nothing_taken_heals_nothing()
        {
            var (fight, boss, player) = Fight(bossHp: 400);
            var outcomes = EffectEngine.ResolveEffects(fight, player, 8625, 2, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.CuraElDanoSufrido, DiceNum = 100, TargetMask = "A", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Empty(outcomes);
        }

        [Fact]
        public void A_786_heals_the_attacker_once_whatever_its_mask_names()
        {
            var (fight, boss, player) = Fight(playerHp: 500);
            var second = Fighter(11, 0, 302);
            fight.AddPlayer(second);
            fight.TriggeringAttacker = player;
            fight.DanoDelDisparo = 400;
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 4806, 1, player, EffectEngine.AlRecibirDano, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.CuraAlAtacante, Value = 50, TargetMask = "A", Triggers = "D",
                                          Forma = 'C', Tamano = 4 } },
                aimedCell: boss.CellId);

            var heal = Assert.Single(outcomes);
            Assert.Equal(player, heal.Sobre);
            Assert.Equal(200, heal.Cura);
            Assert.Equal(700, player.CurrentHP);
        }

        [Fact]
        public void A_786_with_no_attacker_does_nothing()
        {
            var (fight, boss, player) = Fight(playerHp: 500);
            fight.DanoDelDisparo = 400;
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 2610, 1, boss, EffectEngine.AlRecibirDano, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.CuraAlAtacante, Value = 100, TargetMask = "C", Triggers = "D" } },
                aimedCell: boss.CellId);

            Assert.Empty(outcomes);
            Assert.Equal(500, player.CurrentHP);
        }

        [Fact]
        public void A_143_heals_its_die()
        {
            var (fight, boss, _) = Fight(bossHp: 500);
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 1103, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.CuraSinBonos, DiceNum = 200, TargetMask = "C", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Equal(200, Assert.Single(outcomes).Cura);
            Assert.Equal(700, boss.CurrentHP);
        }

        [Fact]
        public void A_78_gives_movement_points_and_leaves_no_row()
        {
            var (fight, boss, _) = Fight();
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 914, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.DevuelvePM, DiceNum = 1, TargetMask = "C", Triggers = "I" } },
                aimedCell: boss.CellId);

            var given = Assert.Single(outcomes);
            Assert.Equal(boss, given.Sobre);
            Assert.Equal(23, given.Caracteristica);
            Assert.Equal(1, given.Cuanto);
            Assert.Null(given.Buff);
        }

        [Fact]
        public void A_320_takes_range_from_the_target_and_gives_it_to_the_thief()
        {
            var (fight, boss, player) = Fight();
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 7202, 1, player, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.RobaAlcance, DiceNum = 2, Duration = 2, TargetMask = "A", Triggers = "I" } },
                aimedCell: player.CellId);

            Assert.Equal(2, outcomes.Count);
            Assert.Equal(-2, player.Buffs.De(19, fight.RoundNumber));
            Assert.Equal(2, boss.Buffs.De(19, fight.RoundNumber));
        }

        [Theory]
        [InlineData(EffectSupport.MinimizeRolls, -1)]
        [InlineData(EffectSupport.MaximizeRolls, 1)]
        public void A_781_or_782_sets_how_the_bearers_dice_fall(int effect, int way)
        {
            var (fight, boss, player) = Fight();
            var outcomes = EffectEngine.ResolveEffects(fight, boss, 3365, 1, player, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = effect, Duration = 1, TargetMask = "A", Triggers = "I" } },
                aimedCell: player.CellId);

            var row = Assert.Single(outcomes).Buff;
            Assert.NotNull(row);
            Assert.Equal(fight.RoundNumber + 1, row.CaducaEnRonda);
            Assert.Equal(way, player.Buffs.AzarAmanado(fight.RoundNumber));
            Assert.Equal(0, boss.Buffs.AzarAmanado(fight.RoundNumber));
        }

        [Fact]
        public void A_1044_keeps_its_spell_off_the_bearer_and_no_other()
        {
            var (fight, boss, player) = Fight();
            EffectEngine.ResolveEffects(fight, boss, 4971, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.InmunidadAlHechizo, DiceNum = 59, Duration = -1, TargetMask = "C", Triggers = "I" } },
                aimedCell: boss.CellId);
            Assert.True(boss.Buffs.InmuneAlHechizo(59, fight.RoundNumber));

            var barred = new[] { new SpellEffect { EffectId = EffectSupport.AddState, Value = 7, TargetMask = "A", Triggers = "I" } };
            Assert.Empty(EffectEngine.ResolveEffects(fight, player, 59, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                                                     barred, aimedCell: boss.CellId));
            Assert.NotEmpty(EffectEngine.ResolveEffects(fight, player, 60, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                                                        barred, aimedCell: boss.CellId));
        }

        [Theory]
        [InlineData(6, 6, 120)]
        [InlineData(3, 6, 60)]
        [InlineData(0, 6, 0)]
        [InlineData(0, 0, 120)]
        public void Damage_by_the_MP_left_is_the_die_in_that_share(int left, int max, int expected)
        {
            var caster = new Fighter { Id = 1, MaxHP = 100, CurrentHP = 100, MaxMP = max, CurrentMP = left };
            Assert.Equal(expected, EffectEngine.BaseSegunLosPMRestantes(120, caster));
        }

        [Theory]
        [InlineData(1012)]
        [InlineData(1013)]
        [InlineData(1014)]
        [InlineData(1015)]
        [InlineData(1016)]
        public void Damage_by_the_MP_left_is_damage(int effect)
        {
            Assert.True(EffectEngine.EsDeDano(effect));
            Assert.True(EffectEngine.PegaSegunLosPMRestantes(effect));
            Assert.Equal(EffectEngine.ModoDeDano.Normal, EffectEngine.ModoDe(effect));
        }

        [Theory]
        [InlineData(2020)]
        [InlineData(786)]
        [InlineData(781)]
        [InlineData(782)]
        [InlineData(1044)]
        [InlineData(143)]
        [InlineData(78)]
        [InlineData(320)]
        [InlineData(1014)]
        [InlineData(1015)]
        public void They_are_on_the_engine_list(int effect)
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(effect, 0, 2));
    }
}
