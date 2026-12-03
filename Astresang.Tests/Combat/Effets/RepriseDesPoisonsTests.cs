using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The doubts left by D1a-50 and D1a-52, settled on the catalogue's own rows (D1a-58):
    /// Toxinas is not switched off, and a monster that casts its poison again refreshes it.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class RepriseDesPoisonsTests
    {
        private const int Sram = 4;
        private const int Toxinas = 12933;         // Sram, casts its poison 28739 on the target
        private const int ToxinasInicial = 28738;  // the initial spell: state 2763 (grade 1) or 2764 (grade 2) on the Sram
        private const int ToxinasVeneno = 28739;
        private const int Picadura = 325;          // a monster's: a blow and a 4 poison under TB, 3 times, MaxStack 4

        private static Fighter Fighter(long id, int team, int cell, int initiative) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        private static (FightInstance Fight, Fighter Caster, Fighter Target) Fight(bool casterIsMonster)
        {
            var fight = new FightInstance(1, 1);
            var player = Fighter(10, 0, 301, casterIsMonster ? 1 : 1000);
            var monster = Fighter(-1, 1, 300, casterIsMonster ? 1000 : 1);
            fight.AddPlayer(player);
            fight.AddOpponent(monster);
            fight.StartFight();
            var caster = casterIsMonster ? monster : player;
            var target = casterIsMonster ? player : monster;
            while (fight.CurrentFighter != caster) fight.NextTurn();
            return (fight, caster, target);
        }

        private static void Cast(FightInstance fight, Fighter caster, int spell, int grade, Fighter target)
        {
            var outcomes = EffectEngine.Resolver(fight, caster, spell, grade, target, EffectEngine.AlLanzar,
                                                 fight.RoundNumber, celdaApuntada: target.CellId);
            FightHandler.EngancharLoPendiente(outcomes, spell, grade, caster.Id, fight.RoundNumber);
        }

        private static void NextTurn(FightInstance fight)
        {
            var quien = fight.NextTurn();
            var leToca = typeof(FightHandler).GetMethod("LeTocaCaer", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (var f in fight.Todos)
            {
                f.Buffs.Barrer(fight.RoundNumber, b => (bool)leToca.Invoke(null, new object[] { fight, quien, b }));
            }
        }

        private static Task Fire(FightInstance fight, Fighter bearer, string trigger)
            => (Task)typeof(FightHandler)
                .GetMethod("EngancheAsync", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { (NetworkStream)null, fight, bearer, trigger });

        // ─── Toxinas ────────────────────────────────────────────────────────────

        /// <summary>
        /// D1a-50 found nobody casting 28738. The Sram's initial spells do, at fight start: it is
        /// of the Sram's initial spell type (1995) and drawn with Toxinas's icon, so ClassPassives
        /// sends it at his grade of Toxinas.
        /// </summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void The_sram_who_knows_toxinas_carries_its_initial_spell_at_his_grade(int grade)
        {
            var propios = ClassPassives.ForFight(Sram, new[] { (Toxinas, grade) });

            Assert.Contains((ToxinasInicial, grade), propios);
        }

        [Theory]
        [InlineData(1, 2763)]
        [InlineData(2, 2764)]
        public void Its_initial_spell_marks_the_sram_for_the_whole_fight(int grade, int state)
        {
            var (fight, me, _) = Fight(casterIsMonster: false);

            Cast(fight, me, ToxinasInicial, grade, me);

            Assert.True(me.Buffs.TieneEstado(state));
        }

        /// <summary>The poison goes off at the target's turn end once the Sram carries his mark, and not without it.</summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public async Task Toxinas_poisons_at_the_targets_turn_end_with_the_sram_marked(bool marked, bool expected)
        {
            var (fight, me, target) = Fight(casterIsMonster: false);
            if (marked) Cast(fight, me, ToxinasInicial, 2, me);

            Cast(fight, me, Toxinas, 2, target);
            Assert.Contains(target.Buffs.ActiveSpells, e => e.Hechizo == ToxinasVeneno);

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            int before = target.CurrentHP;
            await Fire(fight, target, EffectEngine.AlAcabarElTurno);

            Assert.Equal(expected, target.CurrentHP < before);
        }

        // ─── Poisons de monstres relancés ───────────────────────────────────────

        /// <summary>
        /// A monster that casts Picadura on the same target every round: D1a-58 measured one hook,
        /// refreshed (1, 1, 1, 1 ticks), weaker than the official game, where the level's maxStack
        /// (4) lets the casts pile up. Since D1a-62 each cast arms its own hook, three ticks each:
        /// 1, 2, 3, then 3 (the first cast has run out). The setting turned off gives back the refresh.
        /// </summary>
        [Theory]
        [InlineData(true, new[] { 1, 2, 3, 3 })]
        [InlineData(false, new[] { 1, 1, 1, 1 })]
        public async Task A_monster_casting_its_poison_again_stacks_it_up_to_its_max_stack(bool cumul, int[] attendus)
        {
            var reglages = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(Astresang.Server.Reglages.ReglagesServeur).Assembly),
                null, Astresang.Server.Reglages.Profil.Developpement);
            reglages.Changer(CumulDesEnganches.Reglage, cumul ? "true" : "false", "test", "");
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(reglages);

            var (fight, monster, target) = Fight(casterIsMonster: true);
            var perdidas = new List<PerdidaDeVida>();
            void Anotar(FightInstance f, PerdidaDeVida p) { if (f == fight && p.Origen == DamageSource.Poison) perdidas.Add(p); }
            FightEvents.PierdeVida += Anotar;
            try
            {
                var porTurno = new List<int>();
                for (int ronda = 0; ronda < 4; ronda++)
                {
                    Cast(fight, monster, Picadura, 1, target);
                    int ganchos = target.Buffs.ActiveSpells.Count(e => e.Hechizo == Picadura && e.Filas != null);
                    Assert.True(ganchos <= (cumul ? 4 : 1));

                    NextTurn(fight);
                    Assert.Same(target, fight.CurrentFighter);
                    int antes = perdidas.Count;
                    await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
                    porTurno.Add(perdidas.Count - antes);
                    NextTurn(fight);
                }

                Assert.Equal(attendus, porTurno);
            }
            finally
            {
                FightEvents.PierdeVida -= Anotar;
                Astresang.Server.Reglages.ReglagesServeur.Remplacer(null);
            }
        }

        [Fact]
        public void The_cap_is_the_rows_max_stack_and_never_more_than_four_hooks_live_together()
        {
            var buffs = new Fighter { Id = 10 }.Buffs;
            for (int i = 0; i < 6; i++) buffs.ArmarFilas(Picadura, 1, 10 + i, -1, 1, new[] { 1 }, tope: 4);
            var ganchos = buffs.ActiveSpells.Where(e => e.Hechizo == Picadura).ToList();
            Assert.Equal(4, ganchos.Count);
            Assert.Equal(new[] { 12, 13, 14, 15 }, ganchos.Select(g => g.CaducaEnRonda));   // the oldest went first

            var otro = new Fighter { Id = 11 }.Buffs;
            for (int i = 0; i < 3; i++) otro.ArmarFilas(Picadura, 1, 10 + i, -1, 1, new[] { 1 }, tope: 0);
            Assert.Single(otro.ActiveSpells, e => e.Hechizo == Picadura);                       // the old refresh
        }

        /// <summary>Cast once, the same poison goes off three times -- what its trigger's duration says -- then stops.</summary>
        [Fact]
        public async Task A_monsters_poison_cast_once_goes_off_three_times_then_stops()
        {
            var (fight, monster, target) = Fight(casterIsMonster: true);
            Cast(fight, monster, Picadura, 1, target);

            var tirs = new List<bool>();
            for (int ronda = 0; ronda < 5; ronda++)
            {
                NextTurn(fight);
                int before = target.CurrentHP;
                await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
                tirs.Add(target.CurrentHP < before);
                NextTurn(fight);
            }

            Assert.Equal(new[] { true, true, true, false, false }, tirs);
        }
    }
}
