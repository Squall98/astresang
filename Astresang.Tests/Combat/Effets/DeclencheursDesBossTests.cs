using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The triggers of the bosses still silent (D1a-26): DTB and DTE, a poison by its moment; DIS,
    /// a dispel that took something; EACT, a state becoming effective; and tackle, with CT and T.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class DeclencheursDesBossTests
    {
        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static (FightInstance Fight, Fighter Boss, Fighter Player) Fight()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var player = Fighter(10, 0, 301);
            fight.AddOpponent(boss); fight.AddPlayer(player);
            return (fight, boss, player);
        }

        /// <summary>The triggers that go off in one fight, off the bus.</summary>
        private sealed class Saltos : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<(long Quien, string Cual)> Todos { get; } = new();

            public Saltos(FightInstance fight)
            {
                _fight = fight;
                FightEvents.Salta += Anotar;
            }

            private void Anotar(FightInstance fight, Fighter quien, string cual)
            {
                if (fight == _fight) Todos.Add((quien.Id, cual));
            }

            public void Dispose() => FightEvents.Salta -= Anotar;
        }

        private static SpellEffect Fire(int dice) => new() { EffectId = 99, EffectUid = 1, DiceNum = dice, TargetMask = "A", Triggers = "I" };

        // ── DTB, DTE ────────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("TB", "DTB", "DTE")]
        [InlineData("TE", "DTE", "DTB")]
        public async Task A_poison_says_its_moment_of_the_turn(string momento, string salta, string noSalta)
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);

            await FightHandler.ConElOrigenAsync(fight, momento, () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false));

            Assert.Contains((player.Id, salta), saltos.Todos);
            Assert.DoesNotContain((player.Id, noSalta), saltos.Todos);
            // A poison's blow is its DTB/DTE, not D (D1a-59: "D|DTB|DTE" in the data).
            Assert.DoesNotContain((player.Id, EffectEngine.AlRecibirDano), saltos.Todos);
        }

        [Fact]
        public async Task A_blow_that_is_no_poison_says_neither()
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);

            await FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false);
            await FightHandler.ConElOrigenAsync(fight, "D", () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false));

            Assert.DoesNotContain(saltos.Todos, s => s.Cual is "DTB" or "DTE");
        }

        [Fact]
        public async Task A_sub_cast_of_a_poison_is_still_at_that_moment()
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);

            await FightHandler.ConElOrigenAsync(fight, "TE", () =>
                FightHandler.ConElOrigenAsync(fight, "I", () =>
                    FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(30), 2, player, 30, 0, false)));

            Assert.Contains((player.Id, "DTE"), saltos.Todos);
        }

        [Fact]
        public async Task A_multiplier_under_DTE_reads_the_poison_of_a_turn_end_only()
        {
            var (fight, boss, player) = Fight();
            player.Buffs.Poner(new Buff { EffectId = Buffs.DanoSufridoPorCiento, Cuanto = 150, Disparador = "DTE", CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                               fight.SiguienteEmbrujo);

            await FightHandler.ConElOrigenAsync(fight, "TB", () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(100), 2, player, 100, 0, false));
            int alEmpezar = 1000 - player.CurrentHP;
            player.CurrentHP = 1000;
            await FightHandler.ConElOrigenAsync(fight, "TE", () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Fire(100), 2, player, 100, 0, false));
            int alAcabar = 1000 - player.CurrentHP;

            Assert.True(alAcabar > alEmpezar, $"{alAcabar} debería pasar de {alEmpezar}");
        }

        [Fact]
        public void A_row_that_lists_the_poison_and_D_goes_off_once_for_the_blow()
        {
            var (fight, _, _) = Fight();
            var ambas = new SpellEffect { EffectId = 792, Triggers = "D|DTB|DTE" };
            var soloD = new SpellEffect { EffectId = 792, Triggers = "D" };

            fight.GolpeDeTurno = "DTE";
            Assert.False(EffectEngine.YaSaltoConElGolpe(fight, ambas, "DTE"));
            Assert.True(EffectEngine.YaSaltoConElGolpe(fight, ambas, "D"));
            Assert.False(EffectEngine.YaSaltoConElGolpe(fight, soloD, "D"));

            fight.GolpeDeTurno = null;
            Assert.False(EffectEngine.YaSaltoConElGolpe(fight, ambas, "D"));
        }

        // ── DIS ─────────────────────────────────────────────────────────────────────────────

        private static readonly SpellEffect Disipa =
            new() { EffectId = EffectEngine.Desembrujar, EffectUid = 2, TargetMask = "A", Triggers = "I" };

        [Fact]
        public async Task A_dispel_that_takes_something_fires_DIS_on_him()
        {
            var (fight, boss, player) = Fight();
            player.Buffs.Poner(new Buff { Caracteristica = 118, Cuanto = 10, Dispellable = 1, CaducaEnRonda = 9 }, fight.SiguienteEmbrujo);
            using var saltos = new Saltos(fight);

            await FightHandler.AplicarEfectosAsync(null, fight, boss, 31407, 1, player, EffectEngine.AlLanzar,
                                                   player.CellId, tirada: new[] { Disipa });

            Assert.Contains((player.Id, EffectEngine.AlSerDesembrujado), saltos.Todos);
        }

        [Fact]
        public async Task A_dispel_that_takes_nothing_fires_nothing()
        {
            var (fight, boss, player) = Fight();
            player.Buffs.Poner(new Buff { Caracteristica = 118, Cuanto = 10, Dispellable = 0, CaducaEnRonda = 9 }, fight.SiguienteEmbrujo);
            using var saltos = new Saltos(fight);

            await FightHandler.AplicarEfectosAsync(null, fight, boss, 31407, 1, player, EffectEngine.AlLanzar,
                                                   player.CellId, tirada: new[] { Disipa });

            Assert.DoesNotContain((player.Id, EffectEngine.AlSerDesembrujado), saltos.Todos);
        }

        // ── EACT ────────────────────────────────────────────────────────────────────────────

        private static readonly SpellEffect PoneElEstado =
            new() { EffectId = 950, EffectUid = 3, Value = 7, Duration = 2, TargetMask = "A", Triggers = "I" };

        [Fact]
        public async Task A_state_put_fires_EON_and_EACT()
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);

            await FightHandler.AplicarEfectosAsync(null, fight, boss, 31407, 1, player, EffectEngine.AlLanzar,
                                                   player.CellId, tirada: new[] { PoneElEstado });

            Assert.Contains((player.Id, "EON7"), saltos.Todos);
            Assert.Contains((player.Id, "EACT7"), saltos.Todos);
        }

        [Fact]
        public async Task A_state_put_while_held_off_is_not_effective_yet()
        {
            var (fight, boss, player) = Fight();
            player.Buffs.Poner(new Buff { EffectId = Astresang.World.Combat.EffectSupport.DisableState, Estado = 7, CaducaEnRonda = 9 },
                               fight.SiguienteEmbrujo);
            using var saltos = new Saltos(fight);

            await FightHandler.AplicarEfectosAsync(null, fight, boss, 31407, 1, player, EffectEngine.AlLanzar,
                                                   player.CellId, tirada: new[] { PoneElEstado });

            Assert.Contains((player.Id, "EON7"), saltos.Todos);
            Assert.DoesNotContain((player.Id, "EACT7"), saltos.Todos);
        }

        // ── Tackle ──────────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData(62, 107, 11, 5, 8, 4)]   // the guides' worked example: 29,4 % kept
        [InlineData(0, 0, 10, 6, 5, 3)]      // nobody has anything: half kept
        [InlineData(100, 10, 10, 6, 0, 0)]   // dodge enough: nothing
        [InlineData(0, 100, 10, 3, 10, 3)]   // kept rounds to 0: all gone
        public void The_guides_formula(int huida, int bloqueo, int pa, int pm, int pierdePa, int pierdePm)
        {
            var perdida = Placaje.Calcular(pa, pm, huida, new[] { bloqueo });
            Assert.Equal(pierdePa, perdida.PA);
            Assert.Equal(pierdePm, perdida.PM);
        }

        [Fact]
        public void Two_in_contact_multiply()
        {
            Assert.Equal(0.25, Placaje.Conservado(0, new[] { 0, 0 }), 5);
        }

        [Fact]
        public void A_path_stops_at_the_first_cell_that_tackles_and_within_the_MP()
        {
            var camino = new[] { 1, 2, 3, 4, 5 };
            Assert.Equal(2, Placaje.PasosHastaElPlacaje(camino, 6, c => c == 3));
            Assert.Equal(4, Placaje.PasosHastaElPlacaje(camino, 6, _ => false));
            Assert.Equal(1, Placaje.PasosHastaElPlacaje(camino, 1, _ => false));
        }

        private static async Task ConElTacle(bool allumer, System.Func<Task> cuerpo)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer("combat.tacle", allumer ? "true" : "false", "test");
            ReglagesServeur.Remplacer(s);
            try { await cuerpo(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        /// <summary>A row of cells in contact: the boss at 300, the player at 314 (next to it on the grid).</summary>
        private static (FightInstance Fight, Fighter Boss, Fighter Player, List<int> Camino) Contacto()
        {
            var (fight, boss, player) = Fight();
            player.CellId = 314;
            Assert.Equal(1, Astresang.World.Maps.MapGeometry.Distance(boss.CellId, player.CellId));
            return (fight, boss, player, new List<int> { 314, 328, 342 });
        }

        [Fact]
        public async Task Off_nobody_is_tackled()
        {
            var (fight, _, player, camino) = Contacto();
            using var saltos = new Saltos(fight);
            await ConElTacle(false, async () =>
            {
                var sigue = await FightHandler.PasarElPlacajeAsync(null, fight, player, camino);
                Assert.Same(camino, sigue);
            });
            Assert.Equal(10, player.CurrentAP);
            Assert.Equal(6, player.CurrentMP);
            Assert.Empty(saltos.Todos);
        }

        [Fact]
        public void On_by_default()
        {
            Assert.True(FightHandler.TacleAllume);
        }

        [Fact]
        public async Task On_leaving_costs_points_and_fires_CT_and_T()
        {
            var (fight, boss, player, camino) = Contacto();
            using var saltos = new Saltos(fight);
            await ConElTacle(true, async () =>
            {
                var sigue = await FightHandler.PasarElPlacajeAsync(null, fight, player, camino);
                Assert.Equal(camino, sigue);   // half kept: 3 MP, the path is 2 long
            });
            Assert.Equal(5, player.CurrentAP);
            Assert.Equal(3, player.CurrentMP);
            Assert.Contains((boss.Id, EffectEngine.AlPlacar), saltos.Todos);
            Assert.Contains((player.Id, EffectEngine.AlSerPlacado), saltos.Todos);
            // The Nómada fails on it; the Zombi does not count it as walked (it reads the bus, D1a-60).
            Assert.True(fight.TackledThisTurn);
        }

        [Fact]
        public async Task On_with_enough_dodge_nothing_happens()
        {
            var (fight, _, player, camino) = Contacto();
            player.Otras[Placaje.Huida] = 100;
            using var saltos = new Saltos(fight);
            await ConElTacle(true, async () =>
                Assert.Equal(camino, await FightHandler.PasarElPlacajeAsync(null, fight, player, camino)));
            Assert.Equal(6, player.CurrentMP);
            Assert.Empty(saltos.Todos);
        }

        [Fact]
        public async Task A_buff_of_tackle_counts()
        {
            var (fight, boss, player, camino) = Contacto();
            boss.Buffs.Poner(new Buff { Caracteristica = Placaje.Bloqueo, Cuanto = 1000, CaducaEnRonda = -1 }, fight.SiguienteEmbrujo);
            await ConElTacle(true, async () =>
                Assert.Empty(await FightHandler.PasarElPlacajeAsync(null, fight, player, camino)));
            // Kept rounds to none: he stays, and everything is gone.
            Assert.Equal(0, player.CurrentMP);
            Assert.Equal(314, player.CellId);
        }

        [Fact]
        public async Task Allies_do_not_tackle()
        {
            var (fight, boss, player, camino) = Contacto();
            boss.TeamId = player.TeamId;
            using var saltos = new Saltos(fight);
            await ConElTacle(true, async () =>
                Assert.Equal(camino, await FightHandler.PasarElPlacajeAsync(null, fight, player, camino)));
            Assert.Empty(saltos.Todos);
        }
    }
}
