using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>Étape D1b-120 : les points du lot J03 qui se tranchent dans les données du client.</summary>
    [Collection("Réglages du serveur")]
    public class LotJ03DonneesTests
    {
        [Fact]
        public void Le_poison_de_Piqure_325_vit_les_trois_tours_de_son_declencheur()
        {
            var poison = SpellEffects.De(325, 1).Single(e => e.Disparadores().Contains(EffectEngine.AlEmpezarElTurno));
            Assert.Equal((0, 3), (poison.Duration, poison.DuracionDelDisparo));
            Assert.Equal(1 + 3, EffectEngine.CaducidadDeLaFila(poison, 1, deConducta: false));
        }

        [Fact]
        public void Le_13823_attend_la_poussee_pour_lancer_son_coup()
        {
            var attend = SpellEffects.De(13823, 1)
                .Single(e => e.Disparadores().Contains(EffectEngine.AlChocarEmpujado));
            // Le coup écrit sous PD est la copie de la fiche (m_flags 16) : c'est le sous-sort 31025 qui frappe.
            Assert.Equal((1160, 31025), (attend.EffectId, attend.DiceNum));
            Assert.DoesNotContain(EffectEngine.AlLanzar, attend.Disparadores());
            Assert.Contains(SpellEffects.De(31025, 2), e => e.EffectId == 98);
        }

        [Theory]
        [InlineData(12298)]
        [InlineData(12299)]
        [InlineData(12300)]
        [InlineData(12301)]
        public void La_vie_que_le_Croqueleur_perd_par_palier_est_perdue_pour_tout_le_combat(int sort)
        {
            var perte = SpellEffects.De(sort, 1).Single(e => e.EffectId == 1048);
            Assert.Equal((-1, 25), (perte.Duration, perte.DiceNum));
            Assert.NotEqual(1, perte.Dispellable);   // rien à rendre : ni échéance, ni désenvoûtement
        }

        [Theory]
        [InlineData(1406)]
        [InlineData(2883)]
        [InlineData(283)]
        [InlineData(2829)]
        [InlineData(180)]
        [InlineData(2973)]
        [InlineData(2796)]
        public void Les_sept_effets_de_l_inventaire_ont_un_gestionnaire(int effet)
            => Assert.Contains(effet, EffectSupport.HandledDirectly);
    }
}
