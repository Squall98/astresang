using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Two quick fixes of étape D1a-04: the monsters whose only spell is n° 0 now cast it, and a
    /// dungeon's bosses only ever lead the group of its last room.
    /// </summary>
    public class MonsterSpellsAndBossRoomsTests
    {
        /// <summary>
        /// Spell 0 is a real one, the Punch, and SpellLevels has it. Eleven monsters (the
        /// Vigicoffres, the Plush Snatchers, the shop keeper, Testun and Testdeux) have no other and
        /// stood still because the reader skipped every id up to 0.
        /// </summary>
        [Theory]
        [InlineData(7024)]
        [InlineData(5924)]
        [InlineData(5931)]
        public void A_monster_whose_only_spell_is_the_punch_has_it(int monster)
        {
            var stats = DatabaseManager.GetMonsterGradeStats(monster, 0);

            Assert.NotNull(stats);
            Assert.Contains(0, stats!.SpellIds);
            Assert.NotNull(DatabaseManager.GetSpellCombatData(0, 1));
        }

        private const int Meno = 4460;
        private static readonly Func<int, bool> OnlyMenoIsABoss = m => m == Meno;

        /// <summary>
        /// The Capitaine Meno's two Expeditions name no boss in dungeons.json. Read from the
        /// rooms, he is theirs, and the first room may no longer draw him.
        /// </summary>
        [Fact]
        public void An_expedition_takes_its_boss_from_its_rooms()
        {
            var roster = new[] { 4455, 4456, 4457, 4458, 4459, Meno };

            var bosses = MobSpawnManager.BossesOf(Array.Empty<int>(), roster.Concat(roster), OnlyMenoIsABoss);
            Assert.Equal(new[] { Meno }, bosses);

            var first = MobSpawnManager.RosterOfRoom(roster, bosses, lastRoom: false, OnlyMenoIsABoss);
            Assert.DoesNotContain(Meno, first);
            Assert.Equal(5, first.Count);

            var last = MobSpawnManager.RosterOfRoom(roster, bosses, lastRoom: true, OnlyMenoIsABoss);
            Assert.DoesNotContain(Meno, last);
        }

        /// <summary>The bosses a dungeon names are the ones it keeps, even with other bosses about.</summary>
        [Fact]
        public void A_named_boss_wins_over_the_flag()
        {
            var bosses = MobSpawnManager.BossesOf(new[] { 3416 }, new[] { 3384, 3391, 3416 }, _ => true);
            Assert.Equal(new[] { 3416 }, bosses);
        }

        /// <summary>
        /// Before the last room no boss at all, the dungeon's or another's (Kontatrès lists Klime,
        /// Mizz Frizz and Sylargh); in the last room the other dungeons' bosses stay drawable.
        /// </summary>
        [Fact]
        public void No_boss_is_met_before_the_last_room()
        {
            var flagged = new HashSet<int> { 3384, 3391, 3416 };
            var roster = new[] { 3380, 3381, 3384, 3391, 3416 };
            var bosses = new[] { 3416 };

            Assert.Equal(new[] { 3380, 3381 },
                         MobSpawnManager.RosterOfRoom(roster, bosses, lastRoom: false, flagged.Contains));
            Assert.Equal(new[] { 3380, 3381, 3384, 3391 },
                         MobSpawnManager.RosterOfRoom(roster, bosses, lastRoom: true, flagged.Contains));
        }
    }
}
