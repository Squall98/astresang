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
    /// The poisons of the players' spells (D1a-50): nothing at the cast, armed on the target, and off
    /// at his turn as many times as the trigger's duration says. On the catalogue's own rows.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class PoisonsDeJoueurTests
    {
        private const int Arsenico = 12907;      // Sram, 16-18 air under TB, twice
        private const int Sentencia = 13147;     // Iop, its TE row is a copy of a sub-cast's
        private const int Vertebra = 13800;      // Ouginak, its poison lives in 14730
        private const int VertebraHijo = 14730;
        private const int Extincion = 14594;     // Eliotrope, a poison through a portal only
        private const int SaviaParalizante = 13533; // Sadida, under TE, three times

        private static Fighter Fighter(long id, int team, int cell, int initiative) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        /// <summary>A fight on the caster's turn, with the target to play after him or before him.</summary>
        private static (FightInstance Fight, Fighter Me, Fighter Target) Fight(bool targetPlaysAfter = true)
        {
            var fight = new FightInstance(1, 1);
            var me = Fighter(10, 0, 301, targetPlaysAfter ? 1000 : 1);
            var target = Fighter(-1, 1, 300, targetPlaysAfter ? 1 : 1000);
            fight.AddPlayer(me);
            fight.AddOpponent(target);
            fight.StartFight();
            if (fight.CurrentFighter != me) fight.NextTurn();
            Assert.Same(me, fight.CurrentFighter);
            return (fight, me, target);
        }

        private static List<Outcome> Cast(FightInstance fight, Fighter me, int spell, int grade, Fighter target)
        {
            var outcomes = EffectEngine.Resolver(fight, me, spell, grade, target, EffectEngine.AlLanzar,
                                                 fight.RoundNumber, celdaApuntada: target.CellId);
            FightHandler.EngancharLoPendiente(outcomes, spell, grade, me.Id, fight.RoundNumber);
            return outcomes;
        }

        private static Task Fire(FightInstance fight, Fighter bearer, string trigger)
            => (Task)typeof(FightHandler)
                .GetMethod("EngancheAsync", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { (NetworkStream)null, fight, bearer, trigger });

        [Theory]
        [InlineData(Arsenico, 3)]
        [InlineData(SaviaParalizante, 3)]
        public void A_poison_deals_nothing_at_the_cast(int spell, int grade)
        {
            var (fight, me, target) = Fight();

            Assert.DoesNotContain(EffectEngine.Golpes(fight, me, spell, grade, target, target.CellId),
                                  g => g.Efecto.Disparadores().Any(d => d is "TB" or "TE"));
        }

        [Fact]
        public void Its_row_comes_when_its_trigger_does()
        {
            var (fight, me, target) = Fight();

            var golpe = Assert.Single(EffectEngine.Golpes(fight, me, Arsenico, 3, target, target.CellId,
                                                          disparador: EffectEngine.AlEmpezarElTurno, soloAlObjetivo: true));
            Assert.Equal(98, golpe.Efecto.EffectId);
            Assert.Same(target, golpe.Sobre);
        }

        [Fact]
        public async Task It_goes_off_at_the_targets_turn_start_as_many_times_as_it_says()
        {
            var (fight, me, target) = Fight();
            var perdidas = new List<PerdidaDeVida>();
            void Anotar(FightInstance f, PerdidaDeVida p) { if (f == fight) perdidas.Add(p); }
            FightEvents.PierdeVida += Anotar;
            try
            {
                Cast(fight, me, Arsenico, 3, target);
                Assert.Equal(5000, target.CurrentHP);

                // Round 1: the target plays after the caster. Then round 2, then nothing.
                int ronda = fight.RoundNumber;
                await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
                Assert.InRange(5000 - target.CurrentHP, 1, 200);
                int tras1 = target.CurrentHP;

                await Fire(fight, target, EffectEngine.AlAcabarElTurno);
                Assert.Equal(tras1, target.CurrentHP);

                AvanzarRonda(fight, ronda + 1);
                await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
                Assert.True(target.CurrentHP < tras1);
                int tras2 = target.CurrentHP;

                AvanzarRonda(fight, ronda + 2);
                await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
                Assert.Equal(tras2, target.CurrentHP);

                Assert.Equal(2, perdidas.Count);
                Assert.All(perdidas, p => Assert.Equal(DamageSource.Poison, p.Origen));
                Assert.All(perdidas, p => Assert.True(p.Automatico));
            }
            finally
            {
                FightEvents.PierdeVida -= Anotar;
            }
        }

        [Fact]
        public async Task A_target_who_has_already_played_takes_it_in_the_next_round_all_the_same()
        {
            var (fight, me, target) = Fight(targetPlaysAfter: false);
            Cast(fight, me, Arsenico, 3, target);

            int ronda = fight.RoundNumber;
            AvanzarRonda(fight, ronda + 1);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            int tras1 = target.CurrentHP;
            Assert.True(tras1 < 5000);

            AvanzarRonda(fight, ronda + 2);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            int tras2 = target.CurrentHP;
            Assert.True(tras2 < tras1);

            AvanzarRonda(fight, ronda + 3);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(tras2, target.CurrentHP);
        }

        [Fact]
        public void The_poison_of_a_sub_cast_is_armed_on_the_target_and_the_parents_copy_is_not_read()
        {
            var (fight, me, target) = Fight();

            Assert.DoesNotContain(SpellEffects.De(Vertebra, 1), e => EffectEngine.EsDeDano(e.EffectId));
            var outcomes = Cast(fight, me, Vertebra, 1, target);

            Assert.Contains(outcomes, o => o.FilaArmada && o.Sobre == target && o.HechizoOrigen == VertebraHijo);
        }

        [Fact]
        public void A_row_that_copies_a_chained_blow_does_not_hit_with_the_cast()
        {
            var (fight, me, target) = Fight();

            var golpe = Assert.Single(EffectEngine.Golpes(fight, me, Sentencia, 2, target, target.CellId));
            Assert.Equal(EffectEngine.AlLanzar, golpe.Efecto.Triggers);
        }

        [Fact]
        public async Task A_dispel_takes_a_poison_off()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, Arsenico, 3, target);
            Assert.Contains(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);

            var dispel = new SpellEffect { EffectId = EffectEngine.Desembrujar, EffectUid = 7, TargetMask = "A", Triggers = "I" };
            EffectEngine.ResolveEffects(fight, me, 1, 1, target, EffectEngine.AlLanzar, fight.RoundNumber, new[] { dispel },
                                        aimedCell: target.CellId);

            Assert.DoesNotContain(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(5000, target.CurrentHP);
        }

        [Fact]
        public void A_poison_that_says_it_cannot_be_dispelled_stays()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, VertebraHijo, 2, target);
            Assert.Contains(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == VertebraHijo);

            var dispel = new SpellEffect { EffectId = EffectEngine.Desembrujar, EffectUid = 7, TargetMask = "A", Triggers = "I" };
            EffectEngine.ResolveEffects(fight, me, 1, 1, target, EffectEngine.AlLanzar, fight.RoundNumber, new[] { dispel },
                                        aimedCell: target.CellId);

            Assert.Contains(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == VertebraHijo);
        }

        [Fact]
        public void A_row_through_a_portal_does_nothing_without_a_portal()
        {
            var (fight, me, target) = Fight();

            var outcomes = Cast(fight, me, Extincion, 2, target);

            Assert.DoesNotContain(outcomes, o => o.FilaArmada);
            Assert.Empty(EffectEngine.Golpes(fight, me, Extincion, 2, target, target.CellId,
                                             disparador: EffectEngine.AlAcabarElTurno, soloAlObjetivo: true));
        }

        private static void AvanzarRonda(FightInstance fight, int ronda)
        {
            // With each turn start's sweep: a hook falls at its caster's turn (D1a-52).
            var leToca = typeof(FightHandler).GetMethod("LeTocaCaer", BindingFlags.NonPublic | BindingFlags.Static);
            while (fight.RoundNumber < ronda)
            {
                var quien = fight.NextTurn();
                foreach (var f in fight.Todos)
                {
                    f.Buffs.Barrer(fight.RoundNumber, b => (bool)leToca.Invoke(null, new object[] { fight, quien, b }));
                }
            }
        }
    }
}
