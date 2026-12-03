using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Everybody gets the keyring: the characters that already existed and the ones made from now on.
    /// </summary>
    /// <remarks>
    /// In the real game the tutorial hands it over — translation 1111691, "Toma este manojo de
    /// llaves mágicas: te abrirá las puertas de las mazmorras" — and this server does not run that
    /// tutorial. Without it a player can only enter a dungeon by crafting its loose key, so 107 of
    /// the 187 dungeons stay shut for a reason that has nothing to do with the game.
    ///
    /// Two halves, and both are in the database rather than handed out on login: the starter set
    /// for new characters, and a sweep at boot for the ones already there.
    /// </remarks>
    public class KeyringGrantTests
    {
        [Fact]
        public void A_new_character_starts_with_it_in_the_bag()
        {
            // In the BAG and not worn: a quest item that is never equipped and never spent.
            var starter = CharacterCreationHandler.StarterItems;

            Assert.Contains(starter, item => item.Gid == DungeonHandler.Keyring);
            Assert.Equal(Equipment.Bag,
                         starter.First(item => item.Gid == DungeonHandler.Keyring).Slot);
        }

        [Fact]
        public void And_it_is_the_item_the_dungeon_door_actually_looks_for()
        {
            // The one thing that could quietly break this: granting a different number from the one
            // TryTakeTheKey searches the bag for. They are the same constant, and this says so.
            Assert.Equal(10207, DungeonHandler.Keyring);
        }

        [Fact]
        public void Everything_a_new_character_gets_goes_into_the_bag()
        {
            // D1b-261a (DV.199): the starting kit is the Alterya one again (depart.kit = ReglagesDepart.KitAlterya),
            // a gift rather than a uniform: the keyring and the eight pieces of the Intrepid set (S4.6) sit in the bag.
            var starter = CharacterCreationHandler.StarterItems;

            Assert.Equal(9, starter.Count);
            Assert.All(starter, item => Assert.Equal(Equipment.Bag, item.Slot));

            // The keyring alone (D1b-237, DV.184) stays one panel setting away.
            var trousseau = CharacterCreationHandler.LeerElKit(ReglagesDepart.KitOfficiel);
            Assert.Equal(DungeonHandler.Keyring, Assert.Single(trousseau).Gid);
        }

        [Fact]
        public void The_eight_pieces_of_the_set_are_all_there()
        {
            // Set 150: amulet, ring, boots, sword, shield, belt, cloak and hat, in the Alterya kit
            // (the starting value again since D1b-261a, DV.199).
            var set = CharacterCreationHandler.LeerElKit(ReglagesDepart.KitAlterya)
                                              .Where(item => item.Gid != DungeonHandler.Keyring)
                                              .Select(item => item.Gid)
                                              .OrderBy(gid => gid)
                                              .ToArray();

            Assert.Equal(new[] { 10784, 10785, 10794, 10797, 10798, 10799, 10800, 10801 }, set);
        }
    }
}
