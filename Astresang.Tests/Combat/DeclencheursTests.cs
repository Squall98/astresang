using System.Linq;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// « CDBE », le porteur inflige des dégâts à un ennemi (étape D1b-44) : la Nimpatience des
    /// Marteaux-Aigris (sort 24051) monte sur ce déclencheur, que le combat ne tirait jamais.
    /// </summary>
    public class DeclencheursTests
    {
        [Fact]
        public void CDBE_listens_to_the_damage_the_bearer_deals_in_every_element()
        {
            var ligne = new SpellEffect { EffectId = 792, Triggers = "CDBE" };

            Assert.Equal(new[] { "CDN", "CDE", "CDF", "CDW", "CDA" }, ligne.Disparadores().ToArray());
        }

        [Fact]
        public void Other_triggers_are_unchanged()
        {
            var ligne = new SpellEffect { EffectId = 792, Triggers = "TB|DBE" };

            Assert.Equal(new[] { "TB", "DBE" }, ligne.Disparadores().ToArray());
            Assert.Equal(new[] { "I" }, new SpellEffect { EffectId = 1 }.Disparadores().ToArray());
        }

        [Fact]
        public void Nimpatience_and_control_rows_are_not_reported_as_missing()
        {
            Assert.True(EffectEngine.EsFilaLeidaAparte(150));
            Assert.True(EffectEngine.EsFilaLeidaAparte(2027));
            Assert.False(EffectEngine.EsFilaLeidaAparte(98));
        }
    }
}
