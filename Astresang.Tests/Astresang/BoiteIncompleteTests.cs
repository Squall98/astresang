using System.Collections.Generic;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-258 : une boîte (222) dont le groupe manque aux tables du client ne part pas pour ses autres effets.
    /// Groupe 999 016 : absent de datos/objets_usage.json comme de tout fichier d'essai (le groupe 16 de la Lotape
    /// de caramel 13521 a un contenu supposé depuis l'étape D1b-303, datos/boites_supposees.json).
    /// </summary>
    public sealed class BoiteIncompleteTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static EtatUsage Blesse()
            => new(50, 100, new Dictionary<int, int>(), 100);

        private static long Max(long a, long b) => b;

        [Fact]
        public void La_lotape_au_groupe_absent_reste_entiere_meme_blesse()
        {
            // Lotape de caramel : 110 (10 PV) + 222 groupe 16.
            var plan = UsageObjets.Planifier(new[] { E(110, 10), E(222, 0, 0, 999_016) }, "", Blesse(), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
            Assert.Empty(plan.Actions);
        }

        [Fact]
        public void Le_wegalo_ne_donne_pas_son_seul_objet_sans_sa_boite()
        {
            // Wegalo des Weyes Mages 12184 : 209 (objet 11687) + 222 groupe 11 (absent), 981 descriptif.
            var plan = UsageObjets.Planifier(new[] { E(209, 0, 1, 11687), E(222, 0, 0, 999_016), E(981, 0) }, "", Blesse(), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
        }

        [Fact]
        public void Le_soin_seul_part_toujours()
        {
            var plan = UsageObjets.Planifier(new[] { E(110, 10) }, "", Blesse(), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(110, Assert.Single(plan.Actions).Effet.Effect);
        }
    }
}
