using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-61 : les objets qui apprennent quelque chose (parchemins de sort 604, potions
    /// d'attitude 2823, diplômes 724, ornements 726) et le refus de ce qui est déjà acquis.
    /// Identifiants tirés de world.db (objets 718, 719, 10603, 29512, 20723, 18111, 22238, 1635).
    /// </summary>
    public sealed class ApprentissageObjetsTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static EtatUsage Etat(SavoirsUsage? savoirs)
            => new(50, 0, new Dictionary<int, int>(), 100, null, savoirs);

        private static long Max(long a, long b) => b;

        // Les niveaux de sort de world.db utilisés par les parchemins (SpellLevels.Id → SpellId).
        private static int? Niveau(long id) => id switch
        {
            1838 => 368,     // Parchemin de Libération
            2063 => 413,     // Parchemin de Capture d'âmes
            28324 => 6958,   // donnée faussée du Parchemin de Flamiche (DiceSide 1) : sort sans rapport
            _ => null,
        };

        [Fact]
        public void Le_sort_du_parchemin_vient_du_niveau_de_sort_sinon_de_la_condition()
        {
            Assert.Equal(368, EffetsApprentissage.SortDuParchemin(E(604, 0, 0, 1838), "PT!368&PT!24029", Niveau));
            Assert.Equal(413, EffetsApprentissage.SortDuParchemin(E(604, 0, 0, 2063), "", Niveau));
            // DiceSide 1 : la valeur ne désigne pas le bon sort, la condition fait foi (Flamiche 24006).
            Assert.Equal(24006, EffetsApprentissage.SortDuParchemin(E(604, 0, 1, 28324), "PT!24006&PT!350", Niveau));
            // Maîtrise des Invocations (29512) : niveau absent de la base.
            Assert.Equal(18646, EffetsApprentissage.SortDuParchemin(E(604, 0, 1, 18437), "PT!18646&PT!22312", Niveau));
            Assert.Equal(0, EffetsApprentissage.SortDuParchemin(E(604, 0, 1, 1), "", Niveau));
        }

        [Fact]
        public void L_etat_d_un_sort_retire_connu_ou_apprenable()
        {
            var retires = new HashSet<int> { 24006, 350 };
            (int, int)? Paire(int s) => s is 368 or 24029 ? (368, 24029) : null;
            bool Appris(int s) => s == 9348;
            bool Existe(int s) => s is 413 or 9348 or 368 or 24029 or 24006;

            Assert.Equal(EtatSort.Retire, EffetsApprentissage.EtatDuSort(24006, retires, Paire, Appris, Existe));
            Assert.Equal(EtatSort.Connu, EffetsApprentissage.EtatDuSort(368, retires, Paire, Appris, Existe));
            Assert.Equal(EtatSort.Connu, EffetsApprentissage.EtatDuSort(9348, retires, Paire, Appris, Existe));
            Assert.Equal(EtatSort.Apprenable, EffetsApprentissage.EtatDuSort(413, retires, Paire, Appris, Existe));
            Assert.Equal(EtatSort.Inconnu, EffetsApprentissage.EtatDuSort(77777, retires, Paire, Appris, Existe));
        }

        private static SavoirsUsage Sorts(Func<int, EtatSort> etat, string criteres)
            => new(Sort: etat, SortDuParchemin: e => EffetsApprentissage.SortDuParchemin(e, criteres, Niveau));

        [Fact]
        public void Un_parchemin_de_sort_apprenable_part_et_apprend_le_sort()
        {
            var s = Sorts(x => x == 413 ? EtatSort.Apprenable : EtatSort.Inconnu, "");
            var plan = UsageObjets.Planifier(new[] { E(604, 0, 0, 2063) }, "", Etat(s), false, Max);
            Assert.True(plan.Consomme);
            var a = Assert.Single(plan.Actions);
            Assert.Equal(604, a.Effet.Effect);
            Assert.Equal(413, a.Montant);
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void Un_parchemin_de_sort_retire_ou_deja_connu_reste_dans_le_sac()
        {
            // Flamiche : sort commun retiré d'Astresang (D1a-38).
            var retire = Sorts(x => x is 24006 or 350 ? EtatSort.Retire : EtatSort.Inconnu, "PT!24006&PT!350");
            var plan = UsageObjets.Planifier(new[] { E(604, 0, 1, 28324) }, "PT!24006&PT!350", Etat(retire), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);

            // Libération : donnée à tous, déjà connue ; la condition PT!368 refuse avant même l'effet.
            var connu = Sorts(x => x is 368 or 24029 ? EtatSort.Connu : EtatSort.Inconnu, "PT!368&PT!24029");
            plan = UsageObjets.Planifier(new[] { E(604, 0, 0, 1838) }, "PT!368&PT!24029", Etat(connu), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);

            // Sans réponse sur les sorts (serveur sans table) : rien n'est appris, rien ne part.
            plan = UsageObjets.Planifier(new[] { E(604, 0, 0, 2063) }, "", Etat(null), false, Max);
            Assert.False(plan.Consomme);
        }

        [Fact]
        public void Les_criteres_PE_Ot_PT_lisent_ce_que_le_personnage_a()
        {
            var s = new SavoirsUsage(Attitude: a => a == 8, Titre: t => t == 207, Sort: x => x == 368 ? EtatSort.Connu : EtatSort.Apprenable);
            var etat = Etat(s);
            Assert.Equal(MessageJeu.PasLesConditions, Criteres.Refus("PE!8", etat));     // « Lâcher les gaz » déjà connue
            Assert.Null(Criteres.Refus("PE!9", etat));
            Assert.Equal(MessageJeu.PasLesConditions, Criteres.Refus("Ot!207", etat));   // Diplôme de plongée déjà là
            Assert.Null(Criteres.Refus("Ot!206", etat));
            Assert.Null(Criteres.Refus("Ot=207", etat));
            Assert.Equal(MessageJeu.PasLesConditions, Criteres.Refus("PT!368&PT!24029", etat));
            Assert.Null(Criteres.Refus("PT!413", etat));
            // Sans savoirs : laisse passer, comme avant.
            Assert.Null(Criteres.Refus("PE!8&Ot!207&PT!368", Etat(null)));
        }

        [Fact]
        public void Une_potion_d_attitude_apprend_l_attitude_de_sa_valeur()
        {
            var s = new SavoirsUsage(Attitude: a => false);
            var plan = UsageObjets.Planifier(new[] { E(2823, 0, 0, 199), E(983, 0, 0, 180) }, "", Etat(s), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(199, Assert.Single(plan.Actions).Montant);   // Attitude Dragombre
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void Une_attitude_deja_connue_ne_consomme_pas_l_objet()
        {
            var s = new SavoirsUsage(Attitude: a => a is 199 or 8);
            var plan = UsageObjets.Planifier(new[] { E(2823, 0, 0, 199) }, "", Etat(s), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);

            // L'effet 10 (parchemin d'attitude, D1b-32), même sans condition PE! dans l'objet.
            plan = UsageObjets.Planifier(new[] { E(10, 8) }, "", Etat(s), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
        }

        [Fact]
        public void Un_diplome_donne_son_titre_et_pas_deux_fois()
        {
            var neuf = new SavoirsUsage(Titre: t => false);
            var plan = UsageObjets.Planifier(new[] { E(724, 207), E(981, 0) }, "Ot!207", Etat(neuf), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(207, Assert.Single(plan.Actions).Montant);

            var deja = new SavoirsUsage(Titre: t => t == 207);
            plan = UsageObjets.Planifier(new[] { E(724, 207), E(981, 0) }, "", Etat(deja), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
        }

        [Fact]
        public void Un_ornement_se_donne_par_sa_valeur_et_pas_deux_fois()
        {
            var neuf = new SavoirsUsage(Ornement: o => false);
            var plan = UsageObjets.Planifier(new[] { E(726, 1, 0, 152) }, "", Etat(neuf), false, Max);   // Ornement de Guerre
            Assert.True(plan.Consomme);
            Assert.Equal(152, Assert.Single(plan.Actions).Montant);

            var deja = new SavoirsUsage(Ornement: o => o == 152);
            plan = UsageObjets.Planifier(new[] { E(726, 1, 0, 152) }, "", Etat(deja), false, Max);
            Assert.False(plan.Consomme);
        }

        [Fact]
        public void Le_catalogue_du_client_filtre_les_titres_inconnus()
        {
            Assert.Equal(207, EffetsApprentissage.PrevoirCatalogue(207, new List<long> { 206, 207 }).Montant);
            Assert.Equal(0, EffetsApprentissage.PrevoirCatalogue(9999, new List<long> { 206, 207 }).Montant);
            Assert.Equal(12, EffetsApprentissage.PrevoirCatalogue(12, new List<long>()).Montant);   // catalogue absent
            Assert.Equal(0, EffetsApprentissage.PrevoirCatalogue(0, new List<long>()).Montant);
        }

        [Fact]
        public void Les_nouveaux_effets_sont_au_registre()
        {
            foreach (int e in new[] { 604, 2823, 724, 726, 10 })
                Assert.NotNull(UsageObjets.Traitement(e));
        }
    }
}
