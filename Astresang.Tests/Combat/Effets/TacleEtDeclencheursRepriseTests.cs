using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// D1a-68, the third reprise of the bosses: the tackle checked against Ankama's devblog
    /// "tacle déterministe" (rounding of a total tackle, the invisible, one weak enemy that does
    /// not help), the DS / DV / DI kinds of a blow, and a row that goes off once a blow.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class TacleEtDeclencheursRepriseTests
    {
        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static async Task ConReglages(System.Func<Task> cuerpo, params (string Cle, string Valeur)[] cambios)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            foreach (var (cle, valeur) in cambios) s.Changer(cle, valeur, "test");
            ReglagesServeur.Remplacer(s);
            try { await cuerpo(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        private sealed class Saltos : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<(long Quien, string Cual)> Todos { get; } = new();
            public Saltos(FightInstance fight) { _fight = fight; FightEvents.Salta += Anotar; }
            private void Anotar(FightInstance fight, Fighter quien, string cual)
            {
                if (fight == _fight) Todos.Add((quien.Id, cual));
            }
            public void Dispose() => FightEvents.Salta -= Anotar;
        }

        private sealed class Perdidas : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<PerdidaDeVida> Todas { get; } = new();
            public Perdidas(FightInstance fight) { _fight = fight; FightEvents.PierdeVida += Anotar; }
            private void Anotar(FightInstance fight, PerdidaDeVida p)
            {
                if (fight == _fight) Todas.Add(p);
            }
            public void Dispose() => FightEvents.PierdeVida -= Anotar;
        }

        // ── Tackle: the devblog's numbers ───────────────────────────────────────────────────

        [Theory]
        [InlineData(70, 6)]   // tackle >= MP x (dodge + 2) - 2 = 70: total, 0.5 MP kept rounds to none
        [InlineData(69, 5)]   // one under: one MP kept
        public void A_total_tackle_starts_where_the_devblog_says(int bloqueo, int pierdePm)
        {
            var perdida = Placaje.Calcular(0, 6, 10, new[] { bloqueo });
            Assert.Equal(pierdePm, perdida.PM);
        }

        [Fact]
        public void Dodge_over_twice_the_tackle_plus_two_loses_nothing()
        {
            // The devblog's example: 22 dodge against 10 tackle, a share of exactly 1.
            Assert.False(Placaje.Calcular(10, 6, 22, new[] { 10 }).Alguna);
            Assert.True(Placaje.Conservado(21, new[] { 10 }) < 1);
        }

        [Fact]
        public void The_lost_half_point_goes()
        {
            // Half kept of 7 MP: 3.5 lost, rounded half up.
            Assert.Equal(4, Placaje.Calcular(0, 7, 0, new[] { 0 }).PM);
        }

        [Fact]
        public void A_weak_enemy_does_not_help_to_get_away_from_a_strong_one()
        {
            double fuerte = Placaje.Conservado(20, new[] { 100 });
            Assert.Equal(fuerte, Placaje.Conservado(20, new[] { 0, 100 }), 6);
            // Off, the old product: the weak one (share 5.5) more than cancels the strong one.
            Assert.True(Placaje.Conservado(20, new[] { 0, 100 }, plafonner: false) > fuerte);
        }

        private static (FightInstance Fight, Fighter Boss, Fighter Player, List<int> Camino) Contacto()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var player = Fighter(10, 0, 314);
            fight.AddOpponent(boss); fight.AddPlayer(player);
            Assert.Equal(1, Astresang.World.Maps.MapGeometry.Distance(boss.CellId, player.CellId));
            return (fight, boss, player, new List<int> { 314, 328, 342 });
        }

        private static void Invisible(FightInstance fight, Fighter quien)
            => quien.Buffs.Poner(new Buff { EffectId = EffectSupport.Visibility, CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                                 fight.SiguienteEmbrujo);

        [Fact]
        public async Task An_invisible_enemy_does_not_tackle()
        {
            var (fight, boss, player, camino) = Contacto();
            Invisible(fight, boss);
            using var saltos = new Saltos(fight);
            await ConReglages(async () =>
                Assert.Equal(camino, await FightHandler.PasarElPlacajeAsync(null, fight, player, camino)),
                ("combat.tacle", "true"));
            Assert.Equal(6, player.CurrentMP);
            Assert.Equal(10, player.CurrentAP);
            Assert.Empty(saltos.Todos);
        }

        [Fact]
        public async Task The_invisible_always_get_away()
        {
            var (fight, _, player, camino) = Contacto();
            Invisible(fight, player);
            await ConReglages(async () =>
                Assert.Equal(camino, await FightHandler.PasarElPlacajeAsync(null, fight, player, camino)),
                ("combat.tacle", "true"));
            Assert.Equal(6, player.CurrentMP);
        }

        [Fact]
        public async Task Two_enemies_one_of_them_invisible_tackle_as_one()
        {
            var (fight, boss, player, camino) = Contacto();
            var otro = Fighter(-2, 1, 328);
            fight.AddOpponent(otro);
            Assert.Equal(1, Astresang.World.Maps.MapGeometry.Distance(otro.CellId, player.CellId));
            Invisible(fight, otro);
            await ConReglages(async () =>
                await FightHandler.PasarElPlacajeAsync(null, fight, player, camino),
                ("combat.tacle", "true"));
            // Half kept, the boss alone: 5 AP and 3 MP, not the quarter of two.
            Assert.Equal(5, player.CurrentAP);
            Assert.Equal(3, player.CurrentMP);
        }

        // ── DS, DV, DI ──────────────────────────────────────────────────────────────────────

        private static SpellEffect Golpe(int efecto) => new() { EffectId = efecto, EffectUid = 1, DiceNum = 30, TargetMask = "A", Triggers = "I" };

        private static (FightInstance Fight, Fighter Boss, Fighter Player) Fight()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var player = Fighter(10, 0, 301);
            fight.AddOpponent(boss); fight.AddPlayer(player);
            return (fight, boss, player);
        }

        [Fact]
        public async Task A_spells_blow_fires_DS_and_the_weapons_does_not()
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(99), 2, player, 30, 0, false));
            Assert.Contains((player.Id, EffectEngine.DanoDeHechizo), saltos.Todos);

            saltos.Todos.Clear();
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 0, Golpe(99), 2, player, 30, 0, false));
            Assert.Contains((player.Id, EffectEngine.AlRecibirDano), saltos.Todos);
            Assert.DoesNotContain((player.Id, EffectEngine.DanoDeHechizo), saltos.Todos);
        }

        [Fact]
        public async Task A_poison_is_no_spells_blow()
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);
            await ConReglages(() => FightHandler.ConElOrigenAsync(fight, "TB", () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(99), 2, player, 30, 0, false)));
            Assert.Contains((player.Id, "DTB"), saltos.Todos);
            Assert.DoesNotContain((player.Id, EffectEngine.DanoDeHechizo), saltos.Todos);
        }

        [Fact]
        public async Task A_life_steal_fires_DV_and_a_plain_blow_does_not()
        {
            var (fight, boss, player) = Fight();
            using var saltos = new Saltos(fight);
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(91), 3, player, 30, 0, false));
            Assert.Contains((player.Id, EffectEngine.DanoDeRoboDeVida), saltos.Todos);

            saltos.Todos.Clear();
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(96), 3, player, 30, 0, false));
            Assert.DoesNotContain((player.Id, EffectEngine.DanoDeRoboDeVida), saltos.Todos);
        }

        [Fact]
        public async Task A_summons_blow_fires_DI()
        {
            var (fight, boss, player) = Fight();
            var invocado = Fighter(-2, 1, 302);
            invocado.Invocador = boss.Id;
            fight.AddOpponent(invocado);
            using var saltos = new Saltos(fight);
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, invocado, 1, Golpe(99), 2, player, 30, 0, false));
            Assert.Contains((player.Id, EffectEngine.DanoDeInvocacion), saltos.Todos);
        }

        [Fact]
        public async Task A_cut_under_DS_reads_spells_blows_only()
        {
            var (fight, boss, player) = Fight();
            // Glotonería Fab'huritesca: "265 under DS", a flat cut against spells' blows.
            player.Buffs.Poner(new Buff { EffectId = Buffs.DanoRecibidoMenos, Cuanto = 20, Disparador = "DS", CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                               fight.SiguienteEmbrujo);
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(99), 2, player, 100, 0, false));
            int conHechizo = 1000 - player.CurrentHP;
            player.CurrentHP = 1000;
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 0, Golpe(99), 2, player, 100, 0, false));
            int conArma = 1000 - player.CurrentHP;
            Assert.Equal(conArma - 20, conHechizo);
        }

        [Fact]
        public async Task A_cut_under_DI_reads_the_summons_blows()
        {
            var (fight, boss, player) = Fight();
            var invocado = Fighter(-2, 1, 302);
            invocado.Invocador = boss.Id;
            fight.AddOpponent(invocado);
            player.Buffs.Poner(new Buff { EffectId = Buffs.DanoRecibidoMenos, Cuanto = 20, Disparador = "DI", CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                               fight.SiguienteEmbrujo);
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(99), 2, player, 100, 0, false));
            int delJefe = 1000 - player.CurrentHP;
            player.CurrentHP = 1000;
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, invocado, 1, Golpe(99), 2, player, 100, 0, false));
            int delInvocado = 1000 - player.CurrentHP;
            Assert.Equal(delJefe - 20, delInvocado);
        }

        // ── One row, once a blow ────────────────────────────────────────────────────────────

        /// <summary>
        /// 6108's row 4, "+50 power for a turn under APA|D|DG|DT|DTB|DTE|DV|PD|MS|R|MPA" on its
        /// bearer, no cap on the stack: a life steal fires D and DV, and he gains 50, not 100.
        /// </summary>
        private const int Furia = 6108;
        private const int FilaDePotencia = 141510;   // its effectUid: armed rows go by it

        private static int Potencias(Fighter quien) => quien.Buffs.Puestos.Count(b => b.EffectId == 138);

        [Fact]
        public async Task A_row_that_lists_D_and_DV_goes_off_once_on_a_life_steal()
        {
            var (fight, boss, player) = Fight();
            player.Buffs.ArmarFilas(Furia, 1, -1, boss.Id, fight.RoundNumber, new[] { FilaDePotencia });
            using var saltos = new Saltos(fight);

            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(91), 3, player, 50, 0, false));

            Assert.Contains((player.Id, EffectEngine.AlRecibirDano), saltos.Todos);
            Assert.Contains((player.Id, EffectEngine.DanoDeRoboDeVida), saltos.Todos);
            Assert.Equal(1, Potencias(player));
        }

        [Fact]
        public async Task The_next_blow_fires_the_row_again()
        {
            var (fight, boss, player) = Fight();
            player.Buffs.ArmarFilas(Furia, 1, -1, boss.Id, fight.RoundNumber, new[] { FilaDePotencia });

            await ConReglages(async () =>
            {
                await FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(91), 3, player, 50, 0, false);
                await FightHandler.UnGolpeAsync(null, fight, boss, 1, Golpe(91), 3, player, 50, 0, false);
            });

            Assert.Equal(2, Potencias(player));
        }
    }
}
