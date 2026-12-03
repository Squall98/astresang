using System.Text.Json;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Movement
{
    [Collection("MapManager")]
    public sealed class TeleportInteractiveTypeTests
    {
        [Fact]
        public void Measured_minus_one_type_is_not_replaced_by_generic_zero()
        {
            using var json = JsonDocument.Parse("""{"interactiveType":-1}""");

            Assert.Equal(-1, TeleportManager.ReadInteractiveType(json.RootElement));
        }

        [Fact]
        public void Missing_type_uses_the_generic_fallback()
        {
            using var json = JsonDocument.Parse("{}");

            Assert.Equal(TeleportManager.GenericTeleportType,
                         TeleportManager.ReadInteractiveType(json.RootElement));
        }

        [Theory]
        [InlineData(114, true)]
        [InlineData(184, true)]
        [InlineData(339, true)]
        [InlineData(200, false)]
        public void The_import_accepts_the_client_and_legacy_passage_skills(int skill, bool accepted)
        {
            Assert.Equal(accepted, TeleportManager.IsTeleportSkill(skill));
        }
    }
}
