using System.Linq;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>Les sorts communs retirés du jeu (étape D1a-38), tels que le serveur les lit.</summary>
    public class SortsRetiresTests
    {
        /// <summary>Ceux dont l'obtention n'est pas branchée (étape D1b-244) : Flamiche, Maîtrise d'Arme.</summary>
        private static readonly int[] Retires = { 24006, 3506 };

        [Fact]
        public void Le_fichier_retire_les_paires_pas_encore_obtenables()
        {
            var lus = SpellTable.LireLesRetires();
            Assert.Equal(Retires.OrderBy(s => s), lus.OrderBy(s => s));
        }

        [Fact]
        public void Liberation_et_Maitrise_des_invocations_restent()
        {
            var lus = SpellTable.LireLesRetires();
            Assert.DoesNotContain(368, lus);
            Assert.DoesNotContain(18646, lus);
        }

        [Fact]
        public void Un_personnage_n_a_plus_les_sorts_retires()
        {
            var connus = SpellTable.KnownFor(11, 200).Select(k => k.SpellId).ToList();
            Assert.DoesNotContain(connus, Retires.Contains);
            Assert.Contains(368, connus);
            // Maîtrise des Invocations n'est pas retirée : elle se gagne (étape D1b-235, DV.210).
            Assert.DoesNotContain(18646, connus);
            Assert.True(SpellTable.SeGagne(SpellTable.PairOf(18646)!));
        }

        [Fact]
        public void Une_paire_retiree_ne_se_choisit_plus()
        {
            Assert.Null(SpellTable.PairOf(3506));
            Assert.NotNull(SpellTable.PairOf(368));
        }
    }
}
