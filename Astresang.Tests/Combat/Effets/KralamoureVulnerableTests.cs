using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The Kralamoure Géant (423) only loses his 900% resistances through a chain his tentacles
    /// pass on, state by state (31 -> 32 -> 33 -> 34), until he may cast "Vulnérabilité de la
    /// Tourbière" (1106). A fight against him has no end until the players work it: the official
    /// puzzle, not a fault of the server (D1a-66). These read the real spells of world.db.
    /// </summary>
    public class KralamoureVulnerableTests
    {
        private const int Kralamoure = 423;
        private const int Vulnerabilidad = 1106;

        private static Fighter Monster(long id, int monsterId, int cell) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 18, CurrentAP = 18, IsMonster = true, MonsterId = monsterId,
        };

        [Theory]
        [InlineData(1097, 31)]
        [InlineData(1098, 32)]
        [InlineData(1099, 33)]
        [InlineData(Vulnerabilidad, 34)]
        public void Each_link_of_the_chain_waits_for_its_state(int spell, int state)
        {
            var caster = Monster(-1, Kralamoure, 300);
            Assert.False(SpellCriteria.Allows(caster, spell, 1));
            caster.Buffs.PonerEstado(state);
            Assert.True(SpellCriteria.Allows(caster, spell, 1));
        }

        [Fact]
        public void The_last_tentacle_gives_the_Kralamoure_the_state_that_opens_his_vulnerability()
        {
            var fight = new FightInstance(1, 1);
            var krala = Monster(-1, Kralamoure, 300);
            var tentacle = Monster(-2, 1090, 320);
            var player = new Fighter { Id = 10, TeamId = 0, CellId = 334, MaxHP = 1000, CurrentHP = 1000, Level = 200 };
            fight.AddOpponent(krala); fight.AddOpponent(tentacle); fight.AddPlayer(player);
            tentacle.Buffs.PonerEstado(33);

            var rows = SpellEffects.De(1099, 1);
            Assert.Contains(rows, r => r.EffectId == 950 && r.Value == 34);
            EffectEngine.ResolveEffects(fight, tentacle, 1099, 1, player, EffectEngine.AlLanzar, fight.RoundNumber,
                rows.Where(r => r.EffectId == 950).ToList(), aimedCell: player.CellId);

            Assert.True(krala.Buffs.TieneEstado(34));
            Assert.True(SpellCriteria.Allows(krala, Vulnerabilidad, 1));
        }
    }
}
