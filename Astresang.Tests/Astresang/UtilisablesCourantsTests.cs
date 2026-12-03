using System.Collections.Generic;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-257 : utilisables courants (fées d'artifice 237, potions de foyer 830).</summary>
    public sealed class UtilisablesCourantsTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0) => new(effet, valeur, num, side);

        private static EtatUsage Etat() => new(50, 0, new Dictionary<int, int>(), 100);

        private static long Max(long a, long b) => b;

        [Fact]
        public void Une_fee_d_artifice_part_a_l_usage()
        {
            // Petite fée d'artifice rouge 2240 : 237, sort 1810 grade 1.
            var plan = UsageObjets.Planifier(new[] { E(EffetArtifice.LanceArtifice, 0, 1810, 1) }, "", Etat(), false, Max);
            Assert.True(plan.Consomme);
            Assert.Single(plan.Actions);
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void Une_fee_d_artifice_ne_sert_pas_en_combat()
        {
            var plan = UsageObjets.Planifier(new[] { E(EffetArtifice.LanceArtifice, 0, 1810, 1) }, "", Etat(), true, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.ImpossibleEnCombat, plan.Refus);
        }

        [Fact]
        public void Le_feu_se_joue_par_hpt_comme_le_jeu_le_lit()
        {
            // Mesuré en jeu le 29/11 : f1 sort, f2 grade, f3 direction, f5 case, f6 lanceur.
            byte[] corps = EffetArtifice.SortSurCase(lanceur: 13825562, caseCible: 300, sort: 1810, grade: 2);
            var champs = new Dictionary<int, long>();
            foreach (var f in Astresang.Server.Network.ProtoMessage.Parse(corps).Fields) champs[f.FieldNumber] = (long)f.VarIntValue;
            Assert.Equal(1810, champs[1]);
            Assert.Equal(2, champs[2]);
            Assert.Equal(EffetArtifice.Direction, champs[3]);
            Assert.False(champs.ContainsKey(4));
            Assert.Equal(300, champs[5]);
            Assert.Equal(13825562, champs[6]);
            Assert.Equal("hpt", EffetArtifice.MessageSortHorsCombat);
        }

        [Theory]
        [InlineData(EffetFoyer.MaisonDuCompte, true)]    // Potion de foyer 2542
        [InlineData(EffetFoyer.MaisonDeGuilde, true)]    // Potion de foyer de guilde 8883
        [InlineData(3, false)]                           // Mimobionte 14485 : pas une téléportation
        public void La_potion_de_foyer_vise_une_maison(int valeur, bool prevue)
        {
            var plan = UsageObjets.Planifier(new[] { E(EffetFoyer.Foyer, 0, 0, valeur) }, "", Etat(), false, Max);
            if (prevue) Assert.Single(plan.Actions);
            else Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
        }
    }
}
