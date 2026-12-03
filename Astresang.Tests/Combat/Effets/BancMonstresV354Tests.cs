using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-233o : les trois KO du banc des monstres rejoué sur V354. 149 « Cambia la apariencia » est
    /// lu comme 335 (monstre 6218, sorts 16831/16832) ; un sort que les données ne connaissent pas du tout
    /// (460 du monstre 397, 14059 du 2452) est noté à part et ne fait plus un « sort-sans-donnees ».
    /// </summary>
    public class BancMonstresV354Tests
    {
        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 130,
            MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, IsMonster = team == 1,
        };

        [Fact]
        public void Effect_149_has_code()
        {
            Assert.Contains(EffectSupport.ChangeLookBones, EffectSupport.HandledDirectly);
            Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(EffectSupport.ChangeLookBones, 38, 0));
        }

        [Fact]
        public void Effect_149_changes_the_look_as_335_does()
        {
            var fight = new FightInstance(1, 1);
            var monstre = Fighter(-1, 1, 300);
            var joueur = Fighter(10, 0, 301);
            fight.AddOpponent(monstre); fight.AddPlayer(joueur);

            // Spell 16831 of monster 6218: 149 value 1640 for two turns on the caster.
            var outcomes = EffectEngine.ResolveEffects(fight, monstre, 16831, 1, monstre, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectSupport.ChangeLookBones, Value = 1640, Duration = 2, TargetMask = "C", Triggers = "I" } },
                aimedCell: monstre.CellId);

            var cambio = Assert.Single(outcomes);
            Assert.Equal(1640, cambio.Apariencia);
            Assert.Equal(1640, monstre.Buffs.AparienciaEn(fight.RoundNumber));
        }

        [Fact]
        public void Effect_149_without_bones_does_nothing()
        {
            var fight = new FightInstance(1, 1);
            var monstre = Fighter(-1, 1, 300);
            fight.AddOpponent(monstre); fight.AddPlayer(Fighter(10, 0, 301));

            var outcomes = EffectEngine.ResolveEffects(fight, monstre, 16844, 1, monstre, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectSupport.ChangeLookBones, Value = 0, Duration = 1, TargetMask = "C", Triggers = "I" } },
                aimedCell: monstre.CellId);

            Assert.Empty(outcomes);
            Assert.Equal(0, monstre.Buffs.AparienciaEn(fight.RoundNumber));
        }

        [Fact]
        public void A_spell_the_data_do_not_know_is_set_apart_from_a_real_hole()
        {
            var connus = new HashSet<int> { 638, 639, 777 };
            var (sansDonnees, absents) = BancRejeu.TrierLesSortsSansTactique(
                new[] { 460, 638, 639, 777 }, new HashSet<int> { 638, 639 }, connus.Contains);

            Assert.Equal(new[] { 777 }, sansDonnees);
            Assert.Equal(new[] { 460 }, absents);
        }
    }
}
