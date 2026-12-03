using System.Collections.Generic;
using Astresang.Server.Journaux.Combats;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-309b : les monstres du banc qui ne sont boss d'aucun donjon se jouent avec leur groupe réel
    /// (MapMobs de world.db). Le choix du groupe, sans base.
    /// </summary>
    public class BancGroupesReelsTests
    {
        [Fact]
        public void Le_groupe_le_plus_varie_est_pris_et_le_monstre_passe_en_premier()
        {
            var groupes = new List<int[]>
            {
                new[] { 3370 }, new[] { 3370 }, new[] { 3370 },
                new[] { 2849, 3370 }, new[] { 2849, 3370 },
                new[] { 2902, 2849, 3370, 3370 },
                new[] { 1, 2, 3 },
            };
            Assert.Equal(new[] { 3370, 2849, 2902, 3370 }, BancRejeu.ChoisirGroupe(3370, groupes));
        }

        [Fact]
        public void A_egalite_le_plus_frequent_puis_l_ordre()
        {
            var groupes = new List<int[]> { new[] { 5, 9 }, new[] { 5, 7 }, new[] { 7, 5 } };
            Assert.Equal(new[] { 5, 7 }, BancRejeu.ChoisirGroupe(5, groupes));
            Assert.Equal(new[] { 5, 7 }, BancRejeu.ChoisirGroupe(5, new List<int[]> { new[] { 5, 9 }, new[] { 5, 7 } }));
        }

        [Fact]
        public void Seul_de_son_espece_ou_absent()
        {
            var wabbits = new List<int[]> { new[] { 6314, 6314 }, new[] { 6314, 6314, 6314 } };
            Assert.Equal(new[] { 6314, 6314, 6314 }, BancRejeu.ChoisirGroupe(6314, wabbits));
            Assert.Equal(new[] { 42 }, BancRejeu.ChoisirGroupe(42, new List<int[]>()));
        }
    }
}
