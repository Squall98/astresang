using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    /// <summary>
    /// D1a-90 : le banc des sorts posait le mannequin sur la case visée, même quand la zone du sort l'exclut
    /// (anneau, croix sans centre) ; il notait alors « dégâts absents » pour un sort qui marche.
    /// </summary>
    public class BancBalayageCaseToucheeTests
    {
        private static readonly List<int> Sol = Enumerable.Range(0, 560).ToList();
        private const int Lanceur = 200, Visee = 300;

        [Fact]
        public void Zone_sans_centre_le_mannequin_va_dans_la_zone()
        {
            var anneau = new SpellEffect { Forma = Zone.Circulo, Tamano = 2, TamanoMinimo = 1 };
            var zone = EffectEngine.CasillasDelEfecto(anneau, Lanceur, Visee);
            Assert.DoesNotContain(Visee, zone);

            int c = BancRejeu.CaseTouchee(new[] { anneau }, Lanceur, Visee, Sol);

            Assert.NotEqual(Visee, c);
            Assert.NotEqual(Lanceur, c);
            Assert.Contains(c, zone);
        }

        [Fact]
        public void Zone_qui_couvre_la_case_visee_le_mannequin_y_reste()
        {
            var cercle = new SpellEffect { Forma = Zone.Circulo, Tamano = 2 };
            Assert.Equal(Visee, BancRejeu.CaseTouchee(new[] { cercle }, Lanceur, Visee, Sol));
            Assert.Equal(Visee, BancRejeu.CaseTouchee(new[] { new SpellEffect() }, Lanceur, Visee, Sol));
        }

        [Fact]
        public void Seules_les_zones_des_degats_comptent()
        {
            var anneauDeDegats = new SpellEffect { EffectId = 96, Forma = Zone.Circulo, Tamano = 2, TamanoMinimo = 1 };
            var bonusSurLaCase = new SpellEffect { EffectId = 115 };

            int c = BancRejeu.CaseTouchee(new[] { anneauDeDegats, bonusSurLaCase }, Lanceur, Visee, Sol);

            Assert.NotEqual(Visee, c);
            Assert.Contains(c, EffectEngine.CasillasDelEfecto(anneauDeDegats, Lanceur, Visee));
        }

        [Fact]
        public void Une_seule_zone_qui_couvre_suffit_et_sans_effet_rien_ne_bouge()
        {
            var anneau = new SpellEffect { Forma = Zone.Circulo, Tamano = 2, TamanoMinimo = 1 };
            Assert.Equal(Visee, BancRejeu.CaseTouchee(new[] { anneau, new SpellEffect() }, Lanceur, Visee, Sol));
            Assert.Equal(Visee, BancRejeu.CaseTouchee(new SpellEffect[0], Lanceur, Visee, Sol));
        }
    }
}
