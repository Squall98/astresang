using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// 2017, ACTION_TARGET_EXECUTE_SPELL_ON_SOURCE_GLOBAL_LIMITATION: the 1017 with a cap (D1a-17).
    /// </summary>
    /// <remarks>
    /// Each candidate, up to the value, casts the child at the parent's caster. The four Royal
    /// Blops' behaviour spell, Blopreto Real (11749), is one such row: "2017 11749/2 val 1 mask
    /// g,f273..." -- one ally that is not a Blop casts grade 2, which lays state 929 on its "a"
    /// at the Royal's cell: the Royal himself.
    /// </remarks>
    public class TargetCastsOnSourceCappedTests
    {
        private static Fighter Monster(long id, int template, int cell) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, IsMonster = true, MonsterId = template,
        };

        [Fact]
        public void The_candidate_casts_back_at_the_parent_caster_up_to_the_value()
        {
            var (lanzaElCandidato, apunta) = EffectEngine.ComoSublanza(2017);
            Assert.True(lanzaElCandidato);
            Assert.Equal("AlLanzadorPadre", apunta);
            Assert.True(EffectEngine.EsDeLaFamiliaDeSublanzar(2017));
            Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(2017, 0, 0));
        }

        [Fact]
        public void Blopreto_real_lays_its_state_on_the_royal_through_one_ally()
        {
            var fight = new FightInstance(1, 1);
            var royal = Monster(-1, 1184, 300);
            var blop = Monster(-2, 273, 320);       // a Blop: left out by the mask
            var other1 = Monster(-3, 4000, 340);
            var other2 = Monster(-4, 4001, 360);
            fight.AddOpponent(royal); fight.AddOpponent(blop); fight.AddOpponent(other1); fight.AddOpponent(other2);

            var outcomes = EffectEngine.Resolver(fight, royal, 11749, 1, royal, EffectEngine.AlLanzar,
                                                 fight.RoundNumber, celdaApuntada: royal.CellId);

            Assert.Contains(929, royal.Buffs.Estados);
            // The cap: value 1, so one child cast out of the two allies that qualify.
            var children = outcomes.Where(o => o.HechizoOrigen == 11749 && o.NivelOrigen == 2).ToList();
            Assert.Single(children);
            Assert.Equal(royal, children[0].Sobre);
            Assert.DoesNotContain(929, blop.Buffs.Estados);
            Assert.DoesNotContain(929, other1.Buffs.Estados);
            Assert.DoesNotContain(929, other2.Buffs.Estados);
        }

        [Fact]
        public void With_only_blops_around_nobody_casts()
        {
            var fight = new FightInstance(1, 1);
            var royal = Monster(-1, 1184, 300);
            var blop = Monster(-2, 274, 320);
            fight.AddOpponent(royal); fight.AddOpponent(blop);

            EffectEngine.Resolver(fight, royal, 11749, 1, royal, EffectEngine.AlLanzar,
                                  fight.RoundNumber, celdaApuntada: royal.CellId);

            Assert.DoesNotContain(929, royal.Buffs.Estados);
        }
    }
}
