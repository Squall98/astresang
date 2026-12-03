using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-235 (DV.214) : la Carte Rongée 17727 lance la quête 1713 au double-clic.</summary>
    public class ObjetsLancentQueteTests
    {
        [Fact]
        public void Le_fichier_du_depot_donne_la_quete_1713_a_la_carte_rongee()
        {
            var lus = ObjetsLancentQuete.Charger(Astresang.Launcher.Paths.Resolve(ObjetsLancentQuete.Fichier));
            Assert.Equal(1713, lus[17727]);
        }

        [Fact]
        public void L_objet_de_la_liste_recoit_debute_quete_une_seule_fois()
        {
            var avant = ObjetsLancentQuete.Lus;
            try
            {
                ObjetsLancentQuete.Lus = new Dictionary<int, int> { [17727] = 1713 };
                var effets = ObjetsLancentQuete.Completer(17727, new List<Equipment.ItemEffect>());
                var e = Assert.Single(effets);
                Assert.Equal(EffetsLecture.DebuteQuete, e.Effect);
                Assert.Equal(1713, e.Value);
                Assert.Single(ObjetsLancentQuete.Completer(17727, effets));
                Assert.Empty(ObjetsLancentQuete.Completer(1, new List<Equipment.ItemEffect>()));
            }
            finally { ObjetsLancentQuete.Lus = avant; }
        }
    }
}
