using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-261b (DV.194) : une sous-zone sans carte extérieure garde ses monstres sur ses cartes intérieures.
    /// </summary>
    public class InterieursPeuplesTests
    {
        private static InterieursPeuples.Carte C(long id, int? sz, bool ext) => new(id, sz, ext);

        [Fact]
        public void Seules_les_cartes_avec_groupes_d_une_sous_zone_tout_interieure_sont_rouvertes()
        {
            var cartes = new[]
            {
                C(1, 779, false), C(2, 779, false), C(3, 779, false),   // souterrain : rien dehors
                C(10, 5, true), C(11, 5, false),                          // village : une maison
                C(20, null, false),                                       // sous-zone inconnue
            };
            var groupes = new HashSet<long> { 1, 2, 11, 20 };

            var rouvertes = InterieursPeuples.ARouvrir(cartes, groupes);

            Assert.Equal(new long[] { 1, 2 }, rouvertes.OrderBy(x => x));
        }

        [Fact]
        public void Une_seule_carte_exterieure_suffit_a_garder_tout_l_interieur_ferme()
        {
            var cartes = new[] { C(1, 7, false), C(2, 7, false), C(3, 7, true) };
            Assert.Empty(InterieursPeuples.ARouvrir(cartes, new HashSet<long> { 1, 2, 3 }));
        }

        [Fact]
        public void Le_reglage_est_declare_et_allume_au_depart()
        {
            var reglage = new InterieursPeuples().Declarer().Single();
            Assert.Equal(InterieursPeuples.Cle, reglage.Cle);
            Assert.Equal("true", reglage.Defaut);
        }
    }
}
