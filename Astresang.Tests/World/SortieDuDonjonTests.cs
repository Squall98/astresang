using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// After the boss the player leaves by the exit, or by the entrance when the exit map does not
    /// exist in the 3.6 client: the Tofulailler Royal (50) names 10231814 and the winner stayed in
    /// the boss room (D1b-233, replayed by the bot on 28/11).
    /// </summary>
    public class SortieDuDonjonTests
    {
        [Fact]
        public void The_exit_is_kept_when_it_exists()
            => Assert.Equal(10231814, DungeonManager.Sortie(10231814, 96338944, _ => true));

        [Fact]
        public void A_missing_exit_falls_back_to_the_entrance()
            => Assert.Equal(96338944, DungeonManager.Sortie(10231814, 96338944, carte => carte != 10231814));

        [Fact]
        public void No_exit_at_all_is_the_entrance()
            => Assert.Equal(96338944, DungeonManager.Sortie(0, 96338944, _ => true));
    }
}
