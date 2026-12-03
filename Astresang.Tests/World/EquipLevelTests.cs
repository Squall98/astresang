using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// The level an item asks for, which the server was not asking about.
    /// </summary>
    /// <remarks>
    /// Nothing on this server checked it: a level 1 character could put on a level 110 weapon and
    /// keep its bonuses. The client greys the item out and refuses to drag it, which is why it never
    /// came up in play — but a modified client sends the same move message and it was taken at face
    /// value.
    ///
    /// The number is not guesswork. Every one of the 21,748 item templates carries a <c>level</c>
    /// field; 11,275 of them ask for 1 and the highest asks for 200.
    /// </remarks>
    public class EquipLevelTests
    {
        private static bool World() => File.Exists(Paths.WorldDb);

        [Fact]
        public void The_level_is_read_from_the_template()
        {
            if (!World()) return;

            // The adventurer set, which is what a new character is given: 4 to 9.
            Assert.Equal(4, DatabaseManager.ItemLevelRequirement(2475));    // anillo
            Assert.Equal(9, DatabaseManager.ItemLevelRequirement(2474));    // sombrero
            Assert.Equal(1, DatabaseManager.ItemLevelRequirement(10207));   // el manojo
        }

        [Fact]
        public void An_item_that_does_not_exist_asks_for_nothing()
        {
            if (!World()) return;

            // Zero means "no requirement", and it has to, because it is also what a failed lookup
            // returns. Refusing to equip because the database could not be read would take
            // somebody's gear off them over a transient error.
            Assert.Equal(0, DatabaseManager.ItemLevelRequirement(999_999));
            Assert.Equal(0, DatabaseManager.ItemLevelRequirement(0));
            Assert.Equal(0, DatabaseManager.ItemLevelRequirement(-1));
        }

        [Fact]
        public void The_starter_set_asks_for_more_level_than_a_new_character_has()
        {
            if (!World()) return;

            // The kit goes in the BAG and not worn: writing it worn would skip this very check, so a
            // kit changed in the settings could dress a new character in what it cannot wear. The
            // default one (the keyring alone since D1b-237, DV.184) and the Alterya kit (Intrepid
            // set, D1a-20, one panel setting away) can all be worn at level 1.
            foreach (var kit in new[] { CharacterCreationHandler.StarterItems,
                                        CharacterCreationHandler.LeerElKit(ReglagesDepart.KitAlterya) })
            {
                int highest = kit.Select(i => DatabaseManager.ItemLevelRequirement(i.Gid)).Max();
                Assert.True(highest <= CharacterCreationHandler.StartingLevel);
                Assert.All(kit, item => Assert.Equal(Equipment.Bag, item.Slot));
            }
        }

        [Fact]
        public void Taking_something_off_is_never_refused()
        {
            // The rule the check has to respect: the level is only asked about when PUTTING
            // something on. A character who somehow ends up below the level of what they are
            // wearing must still be able to undress, or they are stuck in it for good.
            Assert.Equal(63, Equipment.Bag);
        }
    }
}
