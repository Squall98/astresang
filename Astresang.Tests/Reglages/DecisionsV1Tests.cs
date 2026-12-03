using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Reglages
{
    /// <summary>
    /// Les valeurs de départ tranchées par le responsable du projet le 21/11 (questions pour finir la V1) :
    /// un serveur neuf, ou une copie où personne n'a touché au réglage dans le panel, les applique.
    /// Lues sur un service tout neuf, sans base : seulement les valeurs de départ déclarées.
    /// </summary>
    public class DecisionsV1Tests
    {
        private static ServiceReglages Depart()
            => new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);

        [Fact]
        public void DV129_les_defis_a_succes_sont_imposes_dans_la_salle_du_boss()
        {
            Assert.True(Depart().Booleen(ReglagesDefis.Imposes));
        }

        [Fact]
        public void DV132_un_familier_neuf_part_du_niveau_0()
        {
            Assert.Equal(0, Depart().Entier(ReglagesFamiliers.NiveauDepart));
            Assert.Equal(0, new ReglesFamiliers().NiveauDepart);
        }
    }
}
