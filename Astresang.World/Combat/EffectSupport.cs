using System.Collections.Generic;

namespace Astresang.World.Combat
{
    /// <summary>What the fight engine actually does with an effect.</summary>
    public enum EffectSupportKind
    {
        /// <summary>The engine has code for it by name: pushes, summons, states, healing.</summary>
        Direct = 0,

        /// <summary>
        /// It changes a characteristic, and the engine applies it from the catalogue without
        /// knowing what it is.
        /// </summary>
        Characteristic = 1,

        /// <summary>
        /// Nothing happens. The client still writes it on the spell card, which is exactly what
        /// makes it dangerous.
        /// </summary>
        PanelOnly = 2,
    }

    /// <summary>
    /// Which of the game's 872 effects the engine can actually apply.
    /// </summary>
    /// <remarks>
    /// This is the information the architecture document calls the most useful thing in the whole
    /// spell module. Effect 108 — healing — is the reason this list matters: its catalogue row
    /// carries no characteristic, so it used to fall through to the panel-only branch even though
    /// the spell card said that it healed. Keeping it here makes the implementation explicit.
    ///
    /// There are two ways an effect can work, and they are not the same:
    ///
    /// <code>
    ///   Direct           the engine has code for it by name — a push, a summon, a state
    ///   Characteristic   its Effects row has Characteristic > 0, so the engine applies it
    ///                    generically without knowing what it is. 205 of 872 are like this.
    ///   PanelOnly        neither. It is drawn on the card and does nothing at all.
    /// </code>
    ///
    /// The ids live here rather than in the engine so that the editor, the engine's tests and the
    /// boss report read one list. A test checks that every id of it is still in the engine's code
    /// (<c>EffectSupportTests</c>); the other way round is a rule, not a compiler check: an effect
    /// that gains code is added to <see cref="HandledDirectly"/> in the same change.
    /// </remarks>
    public static class EffectSupport
    {
        // ─── The effects the engine implements by name ────────────────────────────

        /// <summary>Push away from the caster.</summary>
        public const int Push = 5;

        /// <summary>Pull towards the caster.</summary>
        public const int Pull = 6;

        /// <summary>
        /// 1103, "Empuja #1 casilla (sin daños)": the push of Patada and of 54 other spells,
        /// which is a 5 that never collides. In the Patada capture the bomb pushed three cells
        /// and the enemy pushed one both travel as a plain jwe 5 with no damage behind.
        /// </summary>
        public const int PushWithoutDamage = 1103;

        /// <summary>
        /// 783 "Hace retroceder hasta la casilla objetivo" and 1043 "Atrae hasta la casilla
        /// objetivo": the push and the pull whose length is the distance to the aimed cell. The
        /// one moved is the first fighter on the caster's line -- before the aimed cell for the
        /// push, beyond it for the pull. Measured on the Tymobot at 287: Empujoncito aimed at 260
        /// sends the bomb at 273 to 260, Aspirador aimed at 273 brings the bomb at 260 to 273,
        /// both as a plain jwe 5 with from and to.
        /// </summary>
        public const int PushToTargetCell = 783;
        public const int PullToTargetCell = 1043;

        /// <summary>
        /// 50 "Permite levantar al objetivo" and 51 "Lanza a un enemigo": carrying and throwing,
        /// the Pandawa's Karcham and Chamrak and the Tymobot's Pinzas alike. Measured on Pinzas:
        /// "jwe 50 f18{f1=273 f3=-13}" picks the bomb up from 273 and "jwe 51 f27{f1=-13 f2=260}"
        /// throws it to 260, with the bot walking onto 273 in between.
        /// </summary>
        public const int Carry = 50;
        public const int Throw = 51;

        /// <summary>
        /// The two states of a carry: 3 on the one carrying, 8 on the one carried. Read off
        /// Pinzas, whose cast condition is "HS=3|HS!8" -- may throw while carrying, may pick up
        /// while not carried -- and whose pick-up carries "*e3" (the caster is not carrying) and
        /// whose throw "*E3" (he is).
        /// </summary>
        public const int CarryingState = 3;
        public const int CarriedState = 8;

        /// <summary>
        /// 1097 "Crea ilusiones": the caster teleports to the aimed cell and leaves copies of
        /// himself on the cells symmetric to it around the cell he left. 1029 is the
        /// one that takes a copy away: at the caster's next turn start, all of them at once, and
        /// -- the class sheet -- the moment any of them takes damage. 150 is the visibility
        /// switch that goes with it: state 1 as the copies appear, 2 as they go.
        /// </summary>
        /// <remarks>
        /// Measured on the Tymadura capture: the Tymador on 230 aims at 257 (two cells up its
        /// axis), goes there, and the copies -8, -6, -7 appear on 259, 201 and 203 -- (+2,0),
        /// (-2,0) and (0,+2) from 230; (0,-2) is 257, where he now stands. At his next turn:
        /// jto 6, jwe 150 {2}, jwe 1029 per copy, jwi.
        /// </remarks>
        public const int Illusions = 1097;
        public const int IllusionGone = 1029;

        /// <summary>
        /// 1024 "Crea ilusiones", the monsters' twin of 1097 (Chafer Rōnin's Bunshin): the caster goes
        /// to the aimed cell and N copies appear at random close to it (the guide: "placées
        /// aléatoirement proche de lui"), not on the cells symmetric to it as the Tymador's do.
        /// </summary>
        public const int IllusionsAround = 1024;

        /// <summary>1189 "Invoca un doble del lanzador": his own template and grade, his life, not his behaviour spell.</summary>
        public const int CasterDouble = 1189;

        /// <summary>
        /// 2184 "Sigue al lanzador": the bearer walks up to the caster, no MP spent, as far as the
        /// row's number says and not through what is in the way (the guide's "déplacement forcé").
        /// </summary>
        public const int FollowsCaster = 2184;

        /// <summary>2188 "Cambia el comportamiento del monstruo": a number nothing explains. Written down on the fighter.</summary>
        public const int ChangesBehaviour = 2188;

        /// <summary>
        /// 2192: no text in the client, the last effect priority of the catalogue, a first number
        /// from 0 to 91350 and always 100 as the second; no row near it depends on it. Read as a
        /// visual or spoken mark with nothing to apply. **Inferred**, not measured.
        /// </summary>
        public const int MonsterMark = 2192;
        public const int Visibility = 150;
        public const int Teleport = 4;

        public const int PlacePortal = 1181;
        public const int UsePortal = 1182;
        public const int DisablePortal = 1183;
        public const int EnablePortal = 2183;
        public const int RemovePortalsOnCell = 4007;
        public const int FinalHealingBoost = 2971;
        public const int SwapPositions = 8;

        /// <summary>1031, "Hace pasar de turno": Tymadura ends the caster's turn on the spot.</summary>
        public const int EndsTheTurn = 1031;

        /// <summary>
        /// 1033 and 1078, minus and plus a percentage of VITALITY. Measured on Último Aliento:
        /// -50% on 1150 vitality goes out as the sheet's vitality hole f8 = -575 and a buff of
        /// effect 153 ("-#1 vitalidad") worth 575, so the percentage is of the characteristic and
        /// the panel shows the flat number.
        /// </summary>
        public const int VitalityPercentMalus = 1033;
        public const int VitalityPercentBonus = 1078;
        public const int VitalityFlatMalus = 153;

        /// <summary>
        /// The bonus goes out as its own flat effect, 125 "+#1 vitalidad": Vitalidad's 20% on
        /// 1,150 vitality is "jxm 125 dice 230" in its capture, from 25215 at grade 5.
        /// </summary>
        public const int VitalityFlatBonus = 125;

        /// <summary>The caster steps back.</summary>
        public const int StepBack = 1041;

        /// <summary>The caster steps forward.</summary>
        public const int StepForward = 1042;

        /// <summary>Put a state on somebody.</summary>
        public const int AddState = 950;

        /// <summary>Take a state off.</summary>
        public const int RemoveState = 951;

        /// <summary>
        /// "Desactiva el estado #3": the state stays on the bearer, switched off for the row's
        /// duration -- Conde Kontatrás's Reloj de Bolsillo takes his Invulnerable (56) away for a
        /// turn this way, and it is back the turn after with nothing putting it again.
        /// </summary>
        public const int DisableState = 952;

        /// <summary>Cast another spell. This is the one that makes triggers work.</summary>
        public const int CastSpell = 792;

        /// <summary>
        /// Cast another spell from an ordinary spell effect. Class mechanics use this form while
        /// item attitudes mostly use <see cref="CastSpell"/>.
        /// </summary>
        public const int TriggerSpell = 1160;

        /// <summary>
        /// Execute the spell carried in DiceNum on the nearest eligible fighter in the effect
        /// area. Chained spells use states to exclude fighters already visited by the chain.
        /// </summary>
        public const int NearestTargetExecuteSpell = 2160;

        /// <summary>Remove every buff left by one spell.</summary>
        public const int RemoveSpellEffects = 406;

        /// <summary>Replace a fighter's visual appearance for the duration of the buff.</summary>
        public const int ChangeLook = 335;

        /// <summary>
        /// "Cambia la apariencia" (149), the other look change: the same bones in its value as 335, and
        /// the fight action the look goes out with. 456 rows in the spell levels, monster 6218's
        /// 16831/16832 among them; it was left to the panel as not handled (D1b-233o).
        /// </summary>
        public const int ChangeLookBones = 149;

        /// <summary>Summon a creature.</summary>
        public const int Summon = 181;

        /// <summary>
        /// Heal a fixed amount, of FIRE. Scaled by the element's characteristic and by the flat
        /// Heals one.
        /// </summary>
        /// <remarks>
        /// The element is not decoration and leaving it out of the name is how the other five get
        /// forgotten. The catalogue row for 108 reads "#1{{~1~2 a }}#2 de curas de fuego" with
        /// ElementId 2, and all 751 of its occurrences in SpellLevels declare effectElement 2 --
        /// not one is anything else.
        ///
        /// Its five siblings are the same effect in the other elements and NONE of them is
        /// implemented yet, which is worth writing down next to the one that is:
        ///
        /// <code>
        ///   2998  curas de agua              92 occurrences
        ///   2999  curas de aire              66
        ///   3000  curas de tierra            62
        ///   3001  curas neutrales            11
        ///   3002  curas del mejor elemento   30
        /// </code>
        /// </remarks>
        public const int FireHeal = 108;
        public const int BestElementHeal = 3002;
        public const int SpellReflection = 106;
        public const int StealKamas = 130;
        public const int SpellRangeModifiable = 282;
        public const int SpellVisibleTargetRequired = 798;

        /// <summary>Heal a percentage of maximum life.</summary>
        public const int HealPercent = 1109;

        /// <summary>Kill outright.</summary>
        public const int Kill = 141;

        /// <summary>781 and 782: the bearer's dice fall on their lowest or highest face.</summary>
        public const int MinimizeRolls = 781;
        public const int MaximizeRolls = 782;

        /// <summary>1044: the spell in the die does nothing to the bearer.</summary>
        public const int SpellImmunity = 1044;

        /// <summary>1406, "Retire les effets du rang #1 du sort #2": the 406 of one rank.</summary>
        public const int RemoveRankEffects = 1406;

        // The rest of the dungeons' effects coded by D1b-120, by their official action names.

        /// <summary>ACTION_CHARACTER_DODGE_HIT: #1 % of the close blows dodged, stepping back #2 cells.</summary>
        public const int DodgeHit = 9;
        /// <summary>#3 % healed x#2, otherwise damage suffered x#1.</summary>
        public const int HealOrMultiply = 79;
        public const int HealWithoutElement = 81;
        public const int FixedLifeSteal = 82;
        public const int MpLost = 127;
        public const int FixedNeutralDamage = 144;
        /// <summary>The caster's double that takes a summon slot: a monster's, like 1189.</summary>
        public const int CasterDoubleWithSlot = 180;
        /// <summary>ACTION_BOOST_SPELL_DMG: flat damage of one spell, where 293 is its base damage.</summary>
        public const int SpellDamage = 283;
        public const int SpellCooldownSet = 292;
        public const int SpellMaxRangeMinus = 294;
        public const int SpellMinRangeMinus = 295;
        public const int SpellApCostPlus = 296;
        public const int OccupiedCellOff = 297;
        public const int FreeCellOn = 299;
        public const int OccupiedCellOn = 314;
        public const int HealWithoutBoost = 407;
        /// <summary>% of the caster's life, not reduced.</summary>
        public const int CasterLifeNotReduced = 671;
        /// <summary>The Punishment: % of the caster's maximum, whole at half life.</summary>
        public const int CasterMidLife = 672;
        /// <summary>Châtiment: the damage suffered turns into the characteristic of the die's effect.</summary>
        public const int Punishment = 788;
        public const int TriggerTraps = 1025;
        public const int ComboBonus = 1027;
        public const int LifeMalus = 1047;
        /// <summary>Damage suffered turned into heals, #3 % of it.</summary>
        public const int DamageIntoHeal = 1164;
        public const int DispelTraps = 2019;
        public const int DispelRunes = 2024;
        public const int FollowsTarget = 2187;
        public const int KillAndSummonSlave = 2796;
        public const int BestElementSteal = 2828;
        public const int SplashRawBestElement = 2829;
        public const int SplashFinalBestElement = 2830;
        public const int WorstElementSteal = 2890;
        /// <summary>A challenge made good: nothing to draw.</summary>
        public const int ValidateChallenge = 2876;
        public const int ValidateAchievement = 1142;
        public const int TurnTime = 2883;
        public const int SpellMaxRangeSet = 2905;
        public const int SpellMinRangeSet = 2906;
        public const int SpellBaseHeal = 2935;
        /// <summary>#1 % of the damage dealt, healed.</summary>
        public const int CasterSplashHeal = 2973;
        public const int NextTurnTime = 3407;
        public const int NextTurnTimePlus = 3408;
        public const int ForcedPush = 4002;

        /// <summary>Damage effects run from 91 to 100 and carry their element in the catalogue.</summary>
        public const int FirstDamage = 91;

        public const int LastDamage = 100;

        /// <summary>
        /// Category 2 is the weapon-only effects, which the catalogue path deliberately skips.
        /// </summary>
        public const int WeaponCategory = 2;

        /// <summary>
        /// Everything the engine knows by name.
        /// </summary>
        /// <remarks>
        /// The damage range is expanded rather than left as a pair so that a caller can ask about
        /// one effect without knowing there is a range involved.
        ///
        /// This is THE list: the spell screen of the Studio, the engine's tests and the boss report
        /// (bilan_boss.py, which reads the block between the two "moteur" marks below) all take it
        /// from here. It had stayed at the first fifteen while EffectEngine and FightHandler learnt
        /// teleports, swaps, glyphs, shields, sub-casts and special damage, so the screen and the
        /// report called 69 effects missing that were coded -- 26 bosses complete instead of 90.
        /// An effect that gains code is added here in the same change.
        /// </remarks>
        public static readonly IReadOnlySet<int> HandledDirectly = Build();

        private static HashSet<int> Build()
        {
            var known = new HashSet<int>
            {
                // <moteur>
                Push, Pull, StepBack, StepForward,
                AddState, RemoveState,
                CastSpell, TriggerSpell, NearestTargetExecuteSpell,
                RemoveSpellEffects, ChangeLook, ChangeLookBones,
                Summon, FireHeal, HealPercent, Kill,

                // Moves, teleports and swaps.
                Teleport, SwapPositions, 1099, 1100, 1101, 1104, 1105, 1106, 784, 1021, 1022, 1023,
                PlacePortal, UsePortal, DisablePortal, RemovePortalsOnCell,
                FinalHealingBoost,
                PushWithoutDamage, Carry, Throw, PushToTargetCell, PullToTargetCell,
                // Sub-casts.
                793, 1017, 1018, 1019, 2017, 2792, 2793, 2794, 2795, 2960,
                // States, dispels, turns, durations, cooldowns, the life threshold (2872 -> TR<spell>).
                DisableState, 132, 140, EndsTheTurn, 1075, 1036, 1045, 2872,
                // Glyphs, traps and runes.
                400, 401, 402, 1091, 1165, 2018, 2022, 2023, 1026,
                // Summons, resurrections, illusions.
                405, 780, 1034, 147, Illusions, IllusionGone, Visibility, 202,
                // A monster taken in hand by a player: the 2027 row itself says so (D1b-44).
                2027,
                // Shields, heals, life. 1040 is a flat shield when a sheet carries it alone (D1a-17).
                1020, 1039, 1040, 1061, 120, 1048, 90, 1159, 1163, 2998, 2999, 3000, 3001, BestElementHeal,
                VitalityPercentMalus, VitalityPercentBonus,
                // AP and MP theft.
                77, 84, 440, 441,
                // Damage with a mode of its own: the caster's life, the target's, eroded, by points.
                275, 276, 277, 278, 279, 85, 86, 87, 88, 89, 1063, 1064, 1065, 1066, 1067, 1068, 1069,
                1070, 1071, 1092, 1093, 1094, 1095, 1096, 1118, 1119, 1120, 1121, 1122, 1123, 1124,
                1125, 1126, 1127, 1128, 1131, 1132, 1133, 1134, 1135, 1136, 1137, 1138, 1139, 1140,
                2822, 2832,
                // A share of the blow that set the trigger off, splashed (D1a-17), or healed (D1a-18).
                1223, 2020, 786,
                // Dice and spell immunity, a heal nothing grows, MP given, range stolen,
                // damage by the MP left (D1a-18).
                MinimizeRolls, MaximizeRolls, SpellImmunity, 143, 78, 320, 1012, 1013, 1014, 1015, 1016,
                // The blow taken in the bearer's place, and the final blow splashed in an
                // element (D1a-22).
                765, 1224, 1225, 1226, 1227, 1228,
                // Damage returned to the attacker (D1a-22).
                107, 220, SpellReflection, StealKamas,
                // Spell modifiers, script marks, "no further effect", a challenge made to fail (D1a-17).
                293, 3792, 3793, 666, 2877,
                // The rest of the spell modifiers: heals, AP, cooldown, critical, line, sight, casts (D1a-25).
                284, 285, 286, 287, 288, 289, 290, 291, SpellRangeModifiable, SpellVisibleTargetRequired,
                // Illusions scattered, the caster's double, following the caster, the monster's
                // behaviour written down, a mark with nothing to apply (D1a-25).
                IllusionsAround, CasterDouble, FollowsCaster, ChangesBehaviour, MonsterMark,
                // Coded long ago and never listed here (D1b-120).
                280, 281, 1008, 1009, 1011,
                // D1b-120: 1406 and its family.
                RemoveRankEffects, DodgeHit, HealOrMultiply, HealWithoutElement, FixedLifeSteal, MpLost,
                FixedNeutralDamage, CasterDoubleWithSlot, SpellDamage, SpellCooldownSet, SpellMaxRangeMinus,
                SpellMinRangeMinus, SpellApCostPlus, OccupiedCellOff, FreeCellOn, OccupiedCellOn, HealWithoutBoost,
                CasterLifeNotReduced, CasterMidLife, Punishment, TriggerTraps, ComboBonus, LifeMalus, DamageIntoHeal,
                DispelTraps, DispelRunes, FollowsTarget, KillAndSummonSlave, BestElementSteal, SplashRawBestElement,
                SplashFinalBestElement, WorstElementSteal, ValidateChallenge, ValidateAchievement, TurnTime,
                SpellMaxRangeSet, SpellMinRangeSet, SpellBaseHeal, CasterSplashHeal, NextTurnTime, NextTurnTimePlus,
                ForcedPush,
                // </moteur>
            };

            for (int damage = FirstDamage; damage <= LastDamage; damage++) known.Add(damage);
            return known;
        }

        /// <summary>
        /// What the engine will do with one effect, given its row in the catalogue.
        /// </summary>
        /// <param name="effectId">The effect.</param>
        /// <param name="characteristic">Its <c>Effects.Characteristic</c>, or zero.</param>
        /// <param name="category">Its <c>Effects.Category</c>.</param>
        public static EffectSupportKind Classify(int effectId, int characteristic, int category)
        {
            if (HandledDirectly.Contains(effectId)) return EffectSupportKind.Direct;

            // The two conditions the engine's own catalogue query applies, in the same order.
            if (characteristic > 0 && category != WeaponCategory) return EffectSupportKind.Characteristic;

            return EffectSupportKind.PanelOnly;
        }
    }
}
