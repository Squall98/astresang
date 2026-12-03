using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The remaining boss effects, part 1 (D1a-22): the blow intercepted (765), the final blow
    /// splashed in an element (1224-1228), the effects shortened (1075) and the rows that keep
    /// their "dispellable"; and where each loss of life comes from, said on the bus for the
    /// challenges (S10.57).
    /// </summary>
    public class BossEffectsRestantsTests
    {
        private static Fighter Fighter(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = hp, Level = 100,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static (FightInstance Fight, Fighter Boss, Fighter Ally, Fighter Player) Fight()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var ally = Fighter(-2, 1, 301);
            var player = Fighter(10, 0, 302);
            fight.AddOpponent(boss); fight.AddOpponent(ally); fight.AddPlayer(player);
            return (fight, boss, ally, player);
        }

        /// <summary>The losses of life of one fight, off the bus.</summary>
        private sealed class Perdidas : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<PerdidaDeVida> Todas { get; } = new();

            public Perdidas(FightInstance fight)
            {
                _fight = fight;
                FightEvents.PierdeVida += Anotar;
            }

            private void Anotar(FightInstance fight, PerdidaDeVida perdida)
            {
                if (fight == _fight) Todas.Add(perdida);
            }

            public void Dispose() => FightEvents.PierdeVida -= Anotar;
        }

        private static SpellEffect Fire(int dice) => new() { EffectId = 99, EffectUid = 1, DiceNum = dice, TargetMask = "A", Triggers = "I" };

        /// <summary>Splitch's 765: "a" on the whole map, under D -- a row on every ally, the caster's.</summary>
        private static void Intercept(FightInstance fight, Fighter caster, Fighter target, string mask = "g")
            => EffectEngine.ResolveEffects(fight, caster, 6221, 1, target, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = 765, EffectUid = 7, Duration = 2, TargetMask = mask, Triggers = "D",
                                          Forma = 'C', Tamano = 63 } },
                aimedCell: caster.CellId);

        [Fact]
        public void A_765_waits_on_the_ally_with_the_caster_as_who_takes_the_blows()
        {
            var (fight, boss, ally, _) = Fight();
            Intercept(fight, boss, boss);

            Assert.Equal(boss.Id, ally.Buffs.Interceptor(fight.RoundNumber, ally.Id));
            Assert.Equal(0, boss.Buffs.Interceptor(fight.RoundNumber, boss.Id));
        }

        [Fact]
        public void A_765_on_the_caster_himself_intercepts_nothing()
        {
            var (fight, boss, _, _) = Fight();
            Intercept(fight, boss, boss, mask: "a");

            Assert.Equal(0, boss.Buffs.Interceptor(fight.RoundNumber, boss.Id));
        }

        [Fact]
        public void A_765_is_gone_when_its_round_has_passed()
        {
            var (fight, boss, ally, _) = Fight();
            Intercept(fight, boss, boss);
            var fila = ally.Buffs.Puestos.Single(b => b.EffectId == 765);

            Assert.True(fila.CaducaEnRonda > fight.RoundNumber);
            Assert.False(ally.Buffs.Puestos.Any(b => b.EffectId == 765 && b.Pendiente));
        }

        [Fact]
        public async Task The_blow_on_a_bearer_of_765_lands_on_whoever_put_it()
        {
            var (fight, boss, ally, player) = Fight();
            Intercept(fight, boss, boss);
            using var perdidas = new Perdidas(fight);

            await FightHandler.UnGolpeAsync(null, fight, player, 161, Fire(50), 2, ally, 50, 0, false);

            Assert.Equal(1000, ally.CurrentHP);
            Assert.Equal(950, boss.CurrentHP);
            var una = Assert.Single(perdidas.Todas);
            Assert.Equal(boss.Id, una.Quien);
            Assert.Equal(player.Id, una.Autor);
            Assert.True(una.Interceptado);
            Assert.Equal(DamageSource.Direct, una.Origen);
            Assert.False(una.Automatico);
        }

        [Fact]
        public async Task A_dead_interceptor_takes_nothing_and_the_bearer_is_hit()
        {
            var (fight, boss, ally, player) = Fight();
            Intercept(fight, boss, boss);
            boss.CurrentHP = 0;

            await FightHandler.UnGolpeAsync(null, fight, player, 161, Fire(50), 2, ally, 50, 0, false);

            Assert.Equal(950, ally.CurrentHP);
        }

        [Fact]
        public void The_final_blow_splashed_in_an_element_is_a_share_of_the_blow_behind_it()
        {
            var (fight, boss, _, player) = Fight();
            fight.DanoDelDisparo = 120;
            var splash = new SpellEffect { EffectId = 1225, DiceNum = 200 };

            Assert.True(EffectEngine.EsDeDano(1225));
            Assert.Equal(EffectEngine.ModoDeDano.DanoSufrido, EffectEngine.ModoDe(1225));
            Assert.Equal(240, EffectEngine.BaseDelModo(splash, 200, boss, player, fight));
            Assert.Equal(EffectEngine.ModoDeDano.Normal, EffectEngine.ModoDe(EffectEngine.SalpicaElDanoFinal));
        }

        [Fact]
        public async Task A_1225_hits_its_share_in_air_as_a_splash()
        {
            var (fight, boss, _, player) = Fight();
            fight.DanoDelDisparo = 100;
            using var perdidas = new Perdidas(fight);

            await FightHandler.UnGolpeAsync(null, fight, boss, 3587,
                new SpellEffect { EffectId = 1225, EffectUid = 2, DiceNum = 200, TargetMask = "a,A", Triggers = "I" },
                4, player, 200, 0, false);

            Assert.Equal(800, player.CurrentHP);
            var una = Assert.Single(perdidas.Todas);
            Assert.Equal(DamageSource.Splash, una.Origen);
            Assert.Equal(4, una.Elemento);
            Assert.True(una.Automatico);
        }

        [Fact]
        public async Task A_blow_says_the_origin_it_is_given()
        {
            var (fight, boss, _, player) = Fight();
            using var perdidas = new Perdidas(fight);

            await FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false,
                                            fromTurnTrigger: true, origen: DamageSource.Poison);

            var una = Assert.Single(perdidas.Todas);
            Assert.Equal(DamageSource.Poison, una.Origen);
            Assert.True(una.Automatico);
            Assert.Equal(30, una.Cuanto);
        }

        [Fact]
        public async Task A_glyph_blow_takes_the_fights_origin()
        {
            var (fight, boss, _, player) = Fight();
            using var perdidas = new Perdidas(fight);
            fight.CurrentDamageSource = DamageSource.Glyph;

            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(30), 2, boss, 30, 0, false);

            Assert.Equal(DamageSource.Glyph, Assert.Single(perdidas.Todas).Origen);
            Assert.False(perdidas.Todas[0].Automatico);
        }

        [Theory]
        [InlineData("TB", DamageSource.Poison)]
        [InlineData("TE", DamageSource.Poison)]
        [InlineData("D", DamageSource.Reaction)]
        [InlineData("DR", DamageSource.Reaction)]
        [InlineData("I", DamageSource.Direct)]
        public async Task What_a_trigger_fires_lands_with_the_triggers_origin(string disparador, DamageSource origen)
        {
            var (fight, boss, _, player) = Fight();
            using var perdidas = new Perdidas(fight);

            await FightHandler.ConElOrigenAsync(fight, disparador, () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false));

            Assert.Equal(origen, Assert.Single(perdidas.Todas).Origen);
            Assert.Equal(DamageSource.Direct, fight.CurrentDamageSource);
        }

        [Fact]
        public async Task A_cast_inside_a_poison_is_still_a_poison()
        {
            var (fight, boss, _, player) = Fight();
            using var perdidas = new Perdidas(fight);

            await FightHandler.ConElOrigenAsync(fight, "TB", () =>
                FightHandler.ConElOrigenAsync(fight, "D", () =>
                    FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false)));

            Assert.Equal(DamageSource.Poison, Assert.Single(perdidas.Todas).Origen);
        }

        private static void Returns(Fighter bearer, int cuanto, string disparador)
            => bearer.Buffs.Poner(new Buff { EffectId = 107, Cuanto = cuanto, Disparador = disparador, CaducaEnRonda = -1 }, () => 1);

        [Fact]
        public async Task A_direct_blow_returns_its_fixed_amount_to_the_attacker()
        {
            var (fight, boss, _, player) = Fight();
            Returns(boss, 20, "D");
            using var perdidas = new Perdidas(fight);

            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(100), 2, boss, 100, 0, false);

            Assert.Equal(900, boss.CurrentHP);
            Assert.Equal(980, player.CurrentHP);
            var vuelta = perdidas.Todas.Single(p => p.Quien == player.Id);
            Assert.Equal(DamageSource.Reflection, vuelta.Origen);
            Assert.Equal(boss.Id, vuelta.Autor);
            Assert.True(vuelta.Automatico);
        }

        [Fact]
        public async Task What_is_returned_stops_at_half_of_the_blow()
        {
            var (fight, boss, _, player) = Fight();
            Returns(boss, 400, "D");

            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(100), 2, boss, 100, 0, false);

            Assert.Equal(950, player.CurrentHP);
        }

        [Fact]
        public async Task A_row_under_DBE_returns_only_an_enemys_blow()
        {
            var (fight, boss, ally, _) = Fight();
            Returns(boss, 20, "DBE");

            await FightHandler.UnGolpeAsync(null, fight, ally, 1, Fire(100), 2, boss, 100, 0, false);

            Assert.Equal(1000, ally.CurrentHP);
        }

        [Fact]
        public async Task A_poison_a_glyph_and_a_return_are_not_returned()
        {
            var (fight, boss, _, player) = Fight();
            Returns(boss, 20, "D");
            Returns(player, 20, "D");

            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(100), 2, boss, 100, 0, false,
                                            fromTurnTrigger: true, origen: DamageSource.Poison);
            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(100), 2, boss, 100, 0, false,
                                            origen: DamageSource.Glyph);
            Assert.Equal(1000, player.CurrentHP);

            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(100), 2, boss, 100, 0, false);
            Assert.Equal(980, player.CurrentHP);
            Assert.Equal(700, boss.CurrentHP);   // the player's own return does not come back
        }

        [Fact]
        public async Task A_return_that_kills_the_attacker_kills_him()
        {
            var (fight, boss, _, player) = Fight();
            player.CurrentHP = 10;
            Returns(boss, 40, "D");

            await FightHandler.UnGolpeAsync(null, fight, player, 1, Fire(100), 2, boss, 100, 0, false);

            Assert.False(player.IsAlive);
            Assert.Contains(player, fight.Muertos);
        }

        [Fact]
        public async Task A_share_that_kills_kills_and_says_so()
        {
            var (fight, boss, ally, player) = Fight();
            ally.CurrentHP = 40;
            using var perdidas = new Perdidas(fight);

            await FightHandler.PierdeVidaSinGolpeAsync(null, fight, player, new Outcome
            {
                Sobre = ally, Caster = player, VidaQueSeVa = 100, HechizoOrigen = 4806,
                Efecto = new SpellEffect { EffectId = EffectEngine.ReparteElDano },
            }, DamageSource.Share);

            Assert.False(ally.IsAlive);
            var una = Assert.Single(perdidas.Todas);
            Assert.Equal(40, una.Cuanto);
            Assert.Equal(DamageSource.Share, una.Origen);
            Assert.Contains(ally, fight.Muertos);
        }

        [Theory]
        [InlineData("I", DamageSource.Direct)]
        [InlineData("", DamageSource.Direct)]
        [InlineData("TB", DamageSource.Poison)]
        [InlineData("TE", DamageSource.Poison)]
        [InlineData("CMPARR", DamageSource.Poison)]
        [InlineData("D", DamageSource.Reaction)]
        [InlineData("DR", DamageSource.Reaction)]
        [InlineData("X", DamageSource.Reaction)]
        public void A_trigger_says_where_its_blows_come_from(string disparador, DamageSource origen)
            => Assert.Equal(origen, DamageSources.OfTrigger(disparador));

        [Theory]
        [InlineData(DamageSource.Direct, false)]
        [InlineData(DamageSource.Glyph, false)]
        [InlineData(DamageSource.Collision, false)]
        [InlineData(DamageSource.Poison, true)]
        [InlineData(DamageSource.Reaction, true)]
        [InlineData(DamageSource.Splash, true)]
        [InlineData(DamageSource.Share, true)]
        public void Splashes_poisons_and_reactions_are_automatic(DamageSource origen, bool automatico)
            => Assert.Equal(automatico, origen.IsAutomatic());

        [Fact]
        public void Shortening_takes_only_what_can_be_dispelled_and_says_what_fell()
        {
            var bearer = Fighter(2, 1, 301);
            int n = 0;
            bearer.Buffs.PonerEstado(56);
            bearer.Buffs.Poner(new Buff { EffectId = 950, Estado = 56, Dispellable = 1, CaducaEnRonda = 3 }, () => ++n);
            bearer.Buffs.Poner(new Buff { EffectId = 128, Caracteristica = 23, Cuanto = 2, Dispellable = 3, CaducaEnRonda = 3 }, () => ++n);
            bearer.Buffs.Poner(new Buff { EffectId = 125, Caracteristica = 11, Cuanto = 50, Dispellable = 1, CaducaEnRonda = 6 }, () => ++n);

            var caidos = bearer.Buffs.Acortar(2, 1);

            Assert.Equal(950, Assert.Single(caidos).EffectId);
            Assert.False(bearer.Buffs.TieneEstado(56));
            Assert.Equal(2, bearer.Buffs.Puestos.Count);
            Assert.Equal(4, bearer.Buffs.Puestos.Single(b => b.EffectId == 125).CaducaEnRonda);
            Assert.Equal(3, bearer.Buffs.Puestos.Single(b => b.EffectId == 128).CaducaEnRonda);
        }

        [Fact]
        public void A_half_turn_of_confusion_sends_the_spell_to_the_other_side()
        {
            var player = Fighter(10, 0, 300);
            int aim = Astresang.World.Maps.MapGeometry.GetNeighbors(300).First();
            Assert.Equal(aim, FightHandler.CasillaConfundida(player, aim, 1));

            player.Buffs.Poner(new Buff { EffectId = 771, Caracteristica = 74, Cuanto = 2, CaducaEnRonda = -1 }, () => 1);

            Assert.Equal(Astresang.World.Maps.MapGeometry.Reflejar(aim, 300), FightHandler.CasillaConfundida(player, aim, 1));
        }

        [Fact]
        public void A_quarter_turn_one_way_and_back_the_other_leaves_the_aim()
        {
            var player = Fighter(10, 0, 300);
            int aim = Astresang.World.Maps.MapGeometry.GetNeighbors(300).First();
            player.Buffs.Poner(new Buff { EffectId = 771, Caracteristica = 74, Cuanto = 1, CaducaEnRonda = -1 }, () => 1);
            int turned = FightHandler.CasillaConfundida(player, aim, 1);
            player.Buffs.Poner(new Buff { EffectId = 774, Caracteristica = 74, Cuanto = 1, CaducaEnRonda = -1 }, () => 2);

            Assert.NotEqual(aim, turned);
            Assert.Contains(turned, Astresang.World.Maps.MapGeometry.GetNeighbors(300));
            Assert.Equal(aim, FightHandler.CasillaConfundida(player, aim, 1));
        }

        [Fact]
        public void A_row_keeps_the_dispellable_of_its_sheet()
        {
            var (fight, boss, _, _) = Fight();
            EffectEngine.ResolveEffects(fight, boss, 9000, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.MaximizaElAzar, EffectUid = 3, Duration = 2, Dispellable = 1,
                                          TargetMask = "C", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Equal(1, boss.Buffs.Puestos.Single(b => b.EffectId == EffectEngine.MaximizaElAzar).Dispellable);
        }
    }
}
