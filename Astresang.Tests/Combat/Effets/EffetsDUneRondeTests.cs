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
    /// What is put for a round lasts until its caster's next turn, whoever plays first (D1a-52):
    /// the hooks now go like the rows, the shield with its row, and a monster's poison goes off as
    /// many times as its trigger's duration says. Turn by turn, on the catalogue's own rows.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class EffetsDUneRondeTests
    {
        private const int Sentencia = 13147;     // Iop: a state for a round; at the target's turn end, a blow around him
        private const int EstadoSentencia = 657;
        private const int VenenoDeUnTiro = 469;  // monster: 10 neutral under TB, once
        private const int VenenoDeTresTiros = 219; // monster: 10 air under TB, three times

        private static Fighter Lutteur(long id, int team, int cell, int initiative) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        /// <summary>A fight on the caster's turn, its target playing after him or before him.</summary>
        private static (FightInstance Fight, Fighter Caster, Fighter Target) Fight(bool casterIsMonster, bool targetPlaysAfter,
                                                                                   Fighter besideTheMonster = null)
        {
            var fight = new FightInstance(1, 1);
            int deLanzador = targetPlaysAfter ? 1000 : 1, deObjetivo = targetPlaysAfter ? 1 : 1000;
            var player = Lutteur(10, 0, 301, casterIsMonster ? deObjetivo : deLanzador);
            var monster = Lutteur(-1, 1, 300, casterIsMonster ? deLanzador : deObjetivo);
            fight.AddPlayer(player);
            fight.AddOpponent(monster);
            if (besideTheMonster != null) fight.AddOpponent(besideTheMonster);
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

        /// <summary>The next turn, with the sweep of its start: what fell, fell at this turn.</summary>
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

        /// <summary>
        /// Plays <paramref name="turns"/> turns from the caster's and fires the trigger at each of
        /// the target's: the rounds in which <paramref name="hit"/>, the target himself unless
        /// said otherwise, lost life.
        /// </summary>
        private static async Task<List<int>> RoundsItWentOff(FightInstance fight, Fighter target, string trigger, int turns,
                                                             Fighter hit = null)
        {
            hit ??= target;
            var rounds = new List<int>();
            for (int i = 0; i < turns; i++)
            {
                NextTurn(fight);
                if (fight.CurrentFighter != target) continue;
                int before = hit.CurrentHP;
                await Fire(fight, target, trigger);
                if (hit.CurrentHP < before) rounds.Add(fight.RoundNumber);
            }
            return rounds;
        }

        // ─── Sentencia ──────────────────────────────────────────────────────────

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Sentence_goes_off_once_whoever_plays_first(bool targetPlaysAfter)
        {
            // Its blow goes around the target, not on him: a ring of one to two cells.
            var beside = Lutteur(-2, 1, 314, targetPlaysAfter ? 1 : 1000);
            var (fight, me, target) = Fight(casterIsMonster: false, targetPlaysAfter, beside);
            int ronda = fight.RoundNumber;
            Cast(fight, me, Sentencia, 2, target);

            Assert.Equal(new[] { targetPlaysAfter ? ronda : ronda + 1 },
                         await RoundsItWentOff(fight, target, EffectEngine.AlAcabarElTurno, 9, hit: beside));
            Assert.False(target.Buffs.TieneEstado(EstadoSentencia));
        }

        [Fact]
        public void The_sentence_state_and_its_hook_fall_together_at_the_casters_turn()
        {
            var (fight, me, target) = Fight(casterIsMonster: false, targetPlaysAfter: false);
            Cast(fight, me, Sentencia, 2, target);

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            Assert.True(target.Buffs.TieneEstado(EstadoSentencia));
            Assert.Contains(target.Buffs.ActiveSpells, e => e.Hechizo == Sentencia);

            NextTurn(fight);
            Assert.Same(me, fight.CurrentFighter);
            Assert.False(target.Buffs.TieneEstado(EstadoSentencia));
            Assert.DoesNotContain(target.Buffs.ActiveSpells, e => e.Hechizo == Sentencia);
        }

        // ─── A monster's poison ─────────────────────────────────────────────────

        [Fact]
        public async Task A_monsters_one_shot_poison_reaches_a_target_who_plays_before_it()
        {
            var (fight, monster, target) = Fight(casterIsMonster: true, targetPlaysAfter: false);
            int ronda = fight.RoundNumber;
            Cast(fight, monster, VenenoDeUnTiro, 1, target);

            Assert.Equal(new[] { ronda + 1 }, await RoundsItWentOff(fight, target, EffectEngine.AlEmpezarElTurno, 6));
        }

        [Fact]
        public async Task A_monsters_one_shot_poison_goes_off_once_on_a_target_who_plays_after_it()
        {
            var (fight, monster, target) = Fight(casterIsMonster: true, targetPlaysAfter: true);
            int ronda = fight.RoundNumber;
            Cast(fight, monster, VenenoDeUnTiro, 1, target);

            Assert.Equal(new[] { ronda }, await RoundsItWentOff(fight, target, EffectEngine.AlEmpezarElTurno, 6));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_monsters_poison_goes_off_as_many_times_as_its_trigger_says(bool targetPlaysAfter)
        {
            var (fight, monster, target) = Fight(casterIsMonster: true, targetPlaysAfter);
            int ronda = fight.RoundNumber;
            Cast(fight, monster, VenenoDeTresTiros, 1, target);

            int primera = targetPlaysAfter ? ronda : ronda + 1;
            Assert.Equal(new[] { primera, primera + 1, primera + 2 },
                         await RoundsItWentOff(fight, target, EffectEngine.AlEmpezarElTurno, 12));
        }

        [Theory]
        [InlineData(0, 99, 1, 0, 8)]   // a poison, once
        [InlineData(0, 99, 3, 0, 10)]  // three times
        [InlineData(0, 99, 3, 1, 11)]  // on its own caster, at his turn start: his next turn is the first
        [InlineData(0, 99, 63, 0, -1)] // the catalogue's "for the whole fight"
        [InlineData(2, 99, 2, 0, 9)]   // a row with its own duration keeps it
        [InlineData(0, 950, 3, 0, 8)]  // not a poison: as before
        public void An_armed_row_lives_as_long_as_it_says(int duration, int effect, int times, int more, int expected)
        {
            var row = new SpellEffect
            {
                EffectId = effect, Duration = duration, DuracionDelDisparo = times, Triggers = "TB", RondasDeMas = more,
            };
            Assert.Equal(expected, EffectEngine.CaducidadDeLaFila(row, 7, deConducta: false));
        }

        [Fact]
        public void A_behaviour_spells_row_is_for_good_all_the_same()
            => Assert.Equal(-1, EffectEngine.CaducidadDeLaFila(
                new SpellEffect { EffectId = 99, DuracionDelDisparo = 2, Triggers = "TB" }, 7, deConducta: true));

        [Fact]
        public void A_turn_start_row_on_its_own_caster_takes_one_round_more()
        {
            var (fight, monster, _) = Fight(casterIsMonster: true, targetPlaysAfter: true);
            var row = new SpellEffect { EffectId = 99, EffectUid = 7, DuracionDelDisparo = 1, Triggers = "TB", TargetMask = "c" };

            var outcomes = EffectEngine.ResolveEffects(fight, monster, 1, 1, monster, EffectEngine.AlLanzar, fight.RoundNumber,
                                                       new[] { row }, aimedCell: monster.CellId);

            var armada = Assert.Single(outcomes, o => o.FilaArmada);
            Assert.Equal(1, armada.Efecto.RondasDeMas);
        }

        // ─── A turn-start malus from a monster who plays after its target ───────

        private const int MalusDePM = 15141;    // monster 4394: 169 -1 PM, mask A, duration 1, under TB

        [Fact]
        public async Task A_turn_start_malus_falls_at_the_casters_turn_when_he_plays_after_its_target()
        {
            // Seen in play (D1b-233): the player, first in the order, kept -1 MP on two turns.
            var (fight, monster, target) = Fight(casterIsMonster: true, targetPlaysAfter: false);
            Cast(fight, monster, MalusDePM, 1, target);
            Assert.Equal(6, target.CurrentMP);

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(-1, target.Buffs.De(Fighter.CaracteristicaDePuntosDeMovimiento, fight.RoundNumber));
            Assert.Equal(5, target.CurrentMP);

            NextTurn(fight);
            Assert.Same(monster, fight.CurrentFighter);
            Assert.Equal(0, target.Buffs.De(Fighter.CaracteristicaDePuntosDeMovimiento, fight.RoundNumber));

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(6, target.CurrentMP);
        }

        [Fact]
        public async Task A_turn_start_malus_from_a_caster_who_plays_first_still_holds_through_the_targets_turn()
        {
            var (fight, monster, target) = Fight(casterIsMonster: true, targetPlaysAfter: true);
            Cast(fight, monster, MalusDePM, 1, target);

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(5, target.CurrentMP);

            NextTurn(fight);
            Assert.Same(monster, fight.CurrentFighter);
            Assert.Equal(0, target.Buffs.De(Fighter.CaracteristicaDePuntosDeMovimiento, fight.RoundNumber));

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(6, target.CurrentMP);
        }

        // ─── The rest ───────────────────────────────────────────────────────────

        [Fact]
        public void A_hook_whose_casters_turn_never_comes_ends_the_round_after_all_the_same()
        {
            var hook = new Buffs.ActiveSpell { Hechizo = 1, CaducaEnRonda = 5 };
            Assert.True(hook.Vivo(4));
            Assert.True(hook.Vivo(5));
            Assert.False(hook.Vivo(6));
            Assert.True(new Buffs.ActiveSpell { Hechizo = 1, CaducaEnRonda = -1 }.Vivo(99));
        }

        [Fact]
        public void A_one_round_row_on_a_target_who_plays_before_its_caster_counts_through_his_turn()
        {
            var (fight, me, target) = Fight(casterIsMonster: false, targetPlaysAfter: false);
            int ronda = fight.RoundNumber;
            target.Buffs.Poner(new Buff { EffectId = 1079, Caracteristica = Fighter.CaracteristicaDePuntosDeAccion, Cuanto = -2,
                                          Quien = me.Id, EmpiezaEnRonda = ronda, CaducaEnRonda = ronda + 1 }, fight.SiguienteEmbrujo);

            NextTurn(fight);
            Assert.Same(target, fight.CurrentFighter);
            Assert.Equal(-2, target.Buffs.De(Fighter.CaracteristicaDePuntosDeAccion, fight.RoundNumber));

            NextTurn(fight);
            Assert.Same(me, fight.CurrentFighter);
            Assert.Equal(0, target.Buffs.De(Fighter.CaracteristicaDePuntosDeAccion, fight.RoundNumber));
        }

        [Fact]
        public void A_one_round_shield_holds_through_the_enemys_turn_until_its_casters()
        {
            var (fight, me, enemy) = Fight(casterIsMonster: false, targetPlaysAfter: false);
            EffectEngine.ResolveEffects(fight, me, 1, 1, me, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.ShieldPanelEffect, DiceNum = 300, TargetMask = "c", Duration = 1, Triggers = "I" } },
                aimedCell: me.CellId);
            Assert.Equal(300, me.PuntosDeEscudo);

            NextTurn(fight);
            Assert.Same(enemy, fight.CurrentFighter);
            Assert.Equal(300, me.PuntosDeEscudo);

            NextTurn(fight);
            Assert.Same(me, fight.CurrentFighter);
            me.CaducarElEscudo(fight.RoundNumber);  // what the sweep's jya does when the row falls
            Assert.Equal(0, me.PuntosDeEscudo);
        }
    }
}
