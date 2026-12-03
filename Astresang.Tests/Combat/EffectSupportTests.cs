using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Astresang.World.Combat;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Which effects the fight engine can actually apply.
    /// </summary>
    /// <remarks>
    /// This is the classification the spell screen shows and the engine obeys, and they share it so
    /// they cannot disagree; the boss report reads the same list. That every listed effect is
    /// still in the engine's code is checked below; an effect that gains code is added to the list
    /// in the same change (étape D1a-04, which brought the list up to the engine).
    ///
    /// Recounted against world.db after this change, because both sides of the merge carried a
    /// stale number: of the 872 effects, <b>24</b> now have direct code, 211 are applied as a
    /// characteristic, and <b>637 still do nothing at all</b> — carried by 12,117 of the 34,823
    /// spell levels.
    ///
    /// It was 646 doing nothing a few commits ago. The fire heal took one, and rage and the
    /// transformation took three more: 1160 (on 6,709 spell levels, the biggest single one there
    /// was), 406 and 335.
    /// </remarks>
    public class EffectSupportTests
    {
        /// <summary>
        /// Effect 108 has no characteristic and belongs to category 2, but direct support wins over
        /// both catalogue fields. It occurs on 751 spell levels.
        /// </summary>
        [Fact]
        public void Fixed_healing_is_implemented_despite_its_catalogue_row()
        {
            Assert.Equal(EffectSupportKind.Direct,
                         EffectSupport.Classify(EffectSupport.FireHeal, 0, 2));
            Assert.Contains(EffectSupport.FireHeal, EffectSupport.HandledDirectly);
        }

        [Theory]
        [InlineData(EffectSupport.Push)]
        [InlineData(EffectSupport.Pull)]
        [InlineData(EffectSupport.StepBack)]
        [InlineData(EffectSupport.StepForward)]
        [InlineData(EffectSupport.AddState)]
        [InlineData(EffectSupport.RemoveState)]
        [InlineData(EffectSupport.CastSpell)]
        [InlineData(EffectSupport.TriggerSpell)]
        [InlineData(EffectSupport.NearestTargetExecuteSpell)]
        [InlineData(EffectSupport.RemoveSpellEffects)]
        [InlineData(EffectSupport.ChangeLook)]
        [InlineData(EffectSupport.Summon)]
        [InlineData(EffectSupport.FireHeal)]
        [InlineData(EffectSupport.HealPercent)]
        [InlineData(EffectSupport.Kill)]
        public void The_effects_with_code_are_reported_as_such(int effectId)
        {
            Assert.Contains(effectId, EffectSupport.HandledDirectly);

            // Direct beats everything: an effect with code is applied whatever its catalogue row
            // says, which is why the order inside Classify matters.
            Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(effectId, 0, 0));
            Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(effectId, 12, 2));
        }

        /// <summary>The damage effects are a range, 91 to 100, and all ten are handled.</summary>
        [Fact]
        public void Every_damage_effect_in_the_range_is_handled()
        {
            for (int effect = EffectSupport.FirstDamage; effect <= EffectSupport.LastDamage; effect++)
            {
                Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(effect, 0, 0));
            }

            // 90 just below is handled, but by name (the life transfer), not as part of the range.
            Assert.DoesNotContain(EffectSupport.LastDamage + 1, EffectSupport.HandledDirectly);
        }

        /// <summary>
        /// The effects EffectEngine and FightHandler learnt after the first fifteen are on the list
        /// too: teleport, swap, glyph, shield, sub-cast, AP theft, damage from the caster's life.
        /// Left off, the Studio and the boss report called them missing.
        /// </summary>
        [Theory]
        [InlineData(EffectSupport.Teleport)]
        [InlineData(EffectSupport.SwapPositions)]
        [InlineData(401)]
        [InlineData(1020)]
        [InlineData(793)]
        [InlineData(84)]
        [InlineData(1092)]
        [InlineData(EffectSupport.PushWithoutDamage)]
        [InlineData(EffectSupport.PlacePortal)]
        [InlineData(EffectSupport.UsePortal)]
        [InlineData(EffectSupport.DisablePortal)]
        public void The_effects_the_engine_learnt_later_are_on_the_list(int effectId)
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(effectId, 0, 0));

        /// <summary>
        /// The five the boss report put first -- 1040, 2017, 2877, 202, 1061 -- were coded by
        /// D1a-17, with 1223; effects still without code are reported as doing nothing.
        /// </summary>
        [Theory]
        [InlineData(3101)]
        public void The_effects_still_missing_do_nothing(int effectId)
            => Assert.Equal(EffectSupportKind.PanelOnly, EffectSupport.Classify(effectId, 0, 0));

        /// <summary>
        /// Every id on the list is still in the engine's code, as a number or as the constant that
        /// names it, so an effect cannot stay listed once its code is gone or mistyped.
        /// </summary>
        [Fact]
        public void Every_listed_effect_is_in_the_engine_code()
        {
            string root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, ".astresang-root"))) root = Path.GetDirectoryName(root)!;

            var code = new StringBuilder();
            foreach (string folder in new[] { "Astresang.Server", "Astresang.World" })
            {
                foreach (string file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
                {
                    if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                        file.EndsWith("EffectSupport.cs")) continue;
                    code.AppendLine(File.ReadAllText(file));
                }
            }
            string all = code.ToString();

            var names = typeof(EffectSupport).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(int))
                .GroupBy(f => (int)f.GetRawConstantValue()!)
                .ToDictionary(g => g.Key, g => g.Select(f => "EffectSupport." + f.Name).ToList());

            var absent = EffectSupport.HandledDirectly
                .Where(id => !Regex.IsMatch(all, $@"(?<![\w.]){id}(?![\w.])") &&
                             !(names.TryGetValue(id, out var named) && named.Any(all.Contains)))
                .OrderBy(id => id).ToList();

            Assert.Empty(absent);
        }

        /// <summary>
        /// An effect with a characteristic is applied generically, without the engine knowing what
        /// it is. 205 of the game's 872 work this way.
        /// </summary>
        [Fact]
        public void An_effect_with_a_characteristic_is_applied()
            => Assert.Equal(EffectSupportKind.Characteristic, EffectSupport.Classify(2000, 12, 0));

        /// <summary>
        /// Category 2 is the weapon-only effects, and the engine's catalogue query skips them. An
        /// effect that only exists on weapons is not applied when a spell carries it.
        /// </summary>
        [Fact]
        public void A_weapon_only_effect_is_not_applied_from_a_spell()
            => Assert.Equal(EffectSupportKind.PanelOnly,
                            EffectSupport.Classify(2000, 12, EffectSupport.WeaponCategory));

        [Fact]
        public void An_effect_with_nothing_at_all_does_nothing()
            => Assert.Equal(EffectSupportKind.PanelOnly, EffectSupport.Classify(9999, 0, 0));

        /// <summary>
        /// A characteristic of zero is not a characteristic. This is the exact condition that
        /// leaves healing dead, so it is worth its own check.
        /// </summary>
        [Fact]
        public void A_characteristic_of_zero_does_not_count()
            => Assert.Equal(EffectSupportKind.PanelOnly, EffectSupport.Classify(2000, 0, 0));
    }
}
