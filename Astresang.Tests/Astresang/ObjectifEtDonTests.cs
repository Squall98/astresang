using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>L'effet 30 est remplacé un instant au registre : seul, pas à côté des autres collections.</summary>
    [CollectionDefinition("ObjectifEtDon", DisableParallelization = true)]
    public sealed class CollectionObjectifEtDon { }

    /// <summary>
    /// Étape D1b-258 : un objet qui ferme un objectif hors liste (30, gardé par D1b-235) ET donne quelque chose
    /// (boîte, sac, objet, kamas) part : le Coffre d'archéologue 32379 (222 groupe 461 + 30 objectif 19524) se
    /// rouvrait sans fin. Seul, l'objectif garde toujours l'objet.
    /// </summary>
    [Collection("ObjectifEtDon")]
    public sealed class ObjectifEtDonTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static EtatUsage Etat() => new(50, 0, new Dictionary<int, int>(), 100);

        private static long Max(long a, long b) => b;

        private static T AvecObjectifQuiAttend<T>(System.Func<T> f)
        {
            var vrai = UsageObjets.Traitement(EffetObjectifQuete.FermeObjectif)!;
            UsageObjets.Inscrire(new EffetUsage(EffetObjectifQuete.FermeObjectif, "essai : objectif qui attend, hors liste",
                (e, etat, t) => new Prevision(1, Garde: true), (c, e, n) => Task.CompletedTask));
            try { return f(); }
            finally { UsageObjets.Inscrire(vrai); }
        }

        [Fact]
        public void Le_sac_qui_ferme_un_objectif_part()
        {
            // Sac : 209 (2 x 289) + 30 objectif.
            var plan = AvecObjectifQuiAttend(() =>
                UsageObjets.Planifier(new[] { E(209, 0, 2, 289), E(30, 0, 0, 19524) }, "", Etat(), false, Max));
            Assert.True(plan.Consomme);
            Assert.Equal(2, plan.Actions.Count);
        }

        [Fact]
        public void L_objectif_seul_garde_l_objet()
        {
            var plan = AvecObjectifQuiAttend(() =>
                UsageObjets.Planifier(new[] { E(30, 0, 0, 19524) }, "", Etat(), false, Max));
            Assert.False(plan.Consomme);
            Assert.Single(plan.Actions);
        }

        [Fact]
        public void La_boite_au_groupe_inconnu_ferme_quand_meme_son_objectif_et_reste_au_sac()
        {
            // Étape D1b-235 : 32382 = 222 groupe absent + 981 descriptif + 30 objectif 19525 (quête 2539).
            var plan = AvecObjectifQuiAttend(() =>
                UsageObjets.Planifier(new[] { E(222, 0, 0, 999_016), E(981, 0), E(30, 0, 0, 19525) }, "", Etat(), false, Max));
            Assert.Null(plan.Refus);
            Assert.False(plan.Consomme);
            Assert.Equal(EffetObjectifQuete.FermeObjectif, Assert.Single(plan.Actions).Effet.Effect);
        }

        [Fact]
        public void Les_dons_qui_consomment_sont_les_quatre_effets_qui_donnent()
            => Assert.Equal(new HashSet<int> { 222, 193, 209, 194 }, UsageObjets.DonsQuiConsomment);
    }
}
