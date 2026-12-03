using System.Collections.Generic;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-162 (G4) : documents (effet 620) et objets qui débutent une quête (effet 34) ne sont plus
    /// « sans effet connu ».
    /// </summary>
    public sealed class EffetsLectureTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static EtatUsage Etat() => new(200, 0, new Dictionary<int, int>(), 100);

        private static long Max(long a, long b) => b;

        [Fact]
        public void Les_deux_effets_sont_inscrits()
        {
            Assert.NotNull(UsageObjets.Traitement(EffetsLecture.ConsulterDocument));
            Assert.NotNull(UsageObjets.Traitement(EffetsLecture.DebuteQuete));
        }

        [Fact]
        public void Une_page_ouvre_son_document_et_reste_dans_le_sac()
        {
            // Page du grimoire du Grand Troumf (19176) : (620, 501, 0, 0) « Consulter #3 ».
            var plan = UsageObjets.Planifier(new[] { E(620, 501) }, "", Etat(), false, Max);
            Assert.False(plan.SansEffetConnu);
            Assert.Null(plan.Refus);
            Assert.False(plan.Consomme);
            var a = Assert.Single(plan.Actions);
            Assert.Equal(620, a.Effet.Effect);
            Assert.Equal(501, a.Montant);
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void Une_lecture_ephemere_s_ouvre_et_disparait()
        {
            // Lecture éphémère - Pensée de Güss (32427) : attitude 30, document 698, et 192 sur elle-même ;
            // le client : « Cet opuscule disparaîtra dès que vous l'aurez lu ». Elle était consommée avant D1b-162.
            var plan = UsageObjets.Planifier(new[] { E(620, 698), E(192, 32427) }, "", Etat(), false, Max);
            Assert.Null(plan.Refus);
            Assert.True(plan.Consomme);
            Assert.Equal(620, Assert.Single(plan.Actions).Effet.Effect);
        }

        [Fact]
        public void Un_document_sans_numero_ne_fait_rien()
        {
            var p = EffetsLecture.PrevoirDocument(0);
            Assert.Equal(0, p.Montant);
            Assert.Equal(MessageJeu.PasLesConditions, p.SiRien);
        }

        [Fact]
        public void Une_lettre_avec_un_objectif_hors_liste_s_ouvre_quand_meme()
        {
            // Lettre du Dark Vlad (14959) : 620 document 379 et 30 objectif 8119 (hors de la liste fermée D1b-92).
            var plan = UsageObjets.Planifier(new[] { E(620, 379), E(30, 0, 0, 8119) }, "", Etat(), false, Max);
            Assert.Null(plan.Refus);
            Assert.False(plan.Consomme);
            Assert.Equal(620, Assert.Single(plan.Actions).Effet.Effect);
        }

        [Fact]
        public void La_quete_debute_si_elle_peut_commencer()
        {
            // Vieille peluche Féca (11268) : (34, 0, 0, 599).
            var p = EffetsLecture.PrevoirQuete(599, q => q == 599, garde: true);
            Assert.Equal(599, p.Montant);
            Assert.True(p.Garde);

            p = EffetsLecture.PrevoirQuete(599, q => q == 599, garde: false);
            Assert.False(p.Garde);
        }

        [Fact]
        public void Une_quete_deja_prise_ou_refusee_laisse_l_objet()
        {
            var p = EffetsLecture.PrevoirQuete(599, q => false, garde: true);
            Assert.Equal(0, p.Montant);
            Assert.Equal(MessageJeu.PasLesConditions, p.SiRien);
            Assert.Equal(0, EffetsLecture.PrevoirQuete(0, q => true, garde: true).Montant);
        }

        [Fact]
        public void Le_reglage_garde_l_objet_par_defaut()
        {
            Assert.True(ReglagesLecture.QueteGardeParDefaut);
            Assert.Contains(new ReglagesLecture().Declarer(), r => r.Cle == ReglagesLecture.QueteGarde);
        }

        [Fact]
        public void La_potion_survoltee_donne_l_experience_du_niveau_1_au_niveau_N()
        {
            Assert.NotNull(UsageObjets.Traitement(EffetPotionSurvoltee.PointsExperience));
            // Table d'essai : plancher du niveau n = 100 × (n − 1).
            long Plancher(int n) => 100L * (n - 1);
            var p = EffetPotionSurvoltee.Prevoir(50, Plancher);   // Potion d'expérience survoltée (50) : (2865, 0, 50, 0)
            Assert.Equal(4900, p.Montant);
            Assert.False(p.Garde);
        }

        [Fact]
        public void La_tempotion_sans_montant_reste_dans_le_sac()
        {
            long Plancher(int n) => 100L * (n - 1);
            Assert.Equal(0, EffetPotionSurvoltee.Prevoir(0, Plancher).Montant);   // Tempotion : (2865, 0, 0, 0)
            Assert.Equal(MessageJeu.PasLesConditions, EffetPotionSurvoltee.Prevoir(0, Plancher).SiRien);
            Assert.Equal(0, EffetPotionSurvoltee.Prevoir(50, null).Montant);       // table absente
        }

        // Relecture D1b-192 (M3), constat non reproduit : une tempotion ne part pas avant son expérience. Son seul effet
        // traité est 2865, qui retire l'objet lui-même : le gestionnaire diffère donc le retrait (ItemUseHandler,
        // « differe ») et ConsommerPourExperience écrit le retrait et l'expérience dans une seule transaction
        // (RelectureObjetsTests : coupure entre les deux = potion gardée). Les trames du niveau partent après.
        [Theory]
        [InlineData(21167)]
        [InlineData(21417)]
        [InlineData(23107)]
        [InlineData(25022)]
        [InlineData(25816)]
        [InlineData(27202)]
        [InlineData(29248)]
        public void Une_tempotion_ne_part_que_dans_la_transaction_de_son_experience(int modele)
        {
            var effets = Astresang.Server.Handlers.ItemUseHandler.EffetsDuModele(modele)!;
            var tempotion = Assert.Single(effets, e => e.Effect == EffetPotionSurvoltee.PointsExperience);
            Assert.Equal((0L, 0L, 0L), (tempotion.Value, tempotion.DiceNum, tempotion.DiceSide));

            // Un seul effet traité, et il retire lui-même : c'est la condition du retrait différé.
            var traite = Assert.Single(effets, e => UsageObjets.Traitement(e.Effect) != null);
            Assert.Equal(EffetPotionSurvoltee.PointsExperience, traite.Effect);
            Assert.True(UsageObjets.Traitement(traite.Effect)!.RetireLuiMeme);
            Assert.Null(UsageObjets.Traitement(traite.Effect)!.Ecrire);

            // Réglage à zéro (livré) : la potion reste ; réglage positif : un plan à une seule action, donc différé.
            Assert.Equal(0, EffetPotionSurvoltee.PrevoirPotion(tempotion, n => n * 100L, 100, 200, () => 0).Montant);
            Assert.Equal(1500, EffetPotionSurvoltee.PrevoirPotion(tempotion, n => n * 100L, 100, 200, () => 1500).Montant);
        }

        [Theory]
        [InlineData(0, 100, 0)]
        [InlineData(1500, 100, 1500)]
        [InlineData(1500, 200, 0)]
        public void Une_tempotion_utilise_la_valeur_locale_en_dessous_du_plafond(long reglage, int niveau, long attendu)
        {
            var effet = E(2865, 0);
            var p = EffetPotionSurvoltee.PrevoirPotion(effet, n => n * 100L, niveau, 200, () => reglage);
            Assert.Equal(attendu, p.Montant);
            Assert.Equal(attendu > 0 ? (MessageJeu?)null : MessageJeu.PasLesConditions, p.SiRien);
            Assert.Equal("0", Assert.Single(new ReglagesTempotions().Declarer()).Defaut);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(4, false)]
        [InlineData(5, false)]
        public void Le_critere_de_type_de_serveur_des_potions_xp_est_verifie(int type, bool permis)
            => Assert.Equal(permis, Criteres.Refus("SC!5&SC!4", Etat() with { TypeServeur = type }) == null);

        [Fact]
        public void Au_niveau_maximum_la_potion_survoltee_reste_dans_le_sac()
        {
            long Plancher(int n) => 100L * (n - 1);
            Assert.Equal(0, EffetPotionSurvoltee.Prevoir(50, Plancher, niveauPerso: 200, niveauMax: 200).Montant);
            Assert.Equal(4900, EffetPotionSurvoltee.Prevoir(50, Plancher, niveauPerso: 199, niveauMax: 200).Montant);
        }
    }
}

