using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-11 : l'usage des objets consommables (la règle, sans session).</summary>
    public sealed class UsageObjetsTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static EtatUsage Etat(long manque = 0, int force = 0, int vita = 0, int niveau = 50, int plafond = 100)
            => new(niveau, manque, new Dictionary<int, int> { [10] = force, [11] = vita }, plafond);

        private static long Max(long a, long b) => b;
        private static long Min(long a, long b) => a;

        [Fact]
        public void Le_message_iuu_mesure_donne_l_uid()
        {
            var d = ItemUseHandler.Lire(Convert.FromHexString("18AE94EBDC03"));
            Assert.Equal(1000000046, d.Uid);
            Assert.Equal(0, d.F1);
            Assert.Null(d.F2);
        }

        [Fact]
        public void Le_jet_suit_les_des_du_jeu()
        {
            Assert.Equal(12, UsageObjets.Jet(E(110, 12), Max));          // Pain d'Incarnam : 12
            Assert.Equal(30, UsageObjets.Jet(E(110, 16, 30), Max));      // Hot dog de tofu : 16 à 30
            Assert.Equal(16, UsageObjets.Jet(E(110, 16, 30), Min));
            Assert.Equal(100, UsageObjets.Jet(E(614, 0, 0, 100), Max));  // sans dés : la valeur
            for (int i = 0; i < 200; i++)
            {
                long j = UsageObjets.Jet(E(110, 16, 30), UsageObjets.TirageAuHasard);
                Assert.InRange(j, 16, 30);
            }
        }

        [Fact]
        public void Le_pain_soigne_sans_depasser_ce_qui_manque()
        {
            var plan = UsageObjets.Planifier(new[] { E(110, 12) }, "", Etat(manque: 500), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(12, Assert.Single(plan.Actions).Montant);

            plan = UsageObjets.Planifier(new[] { E(110, 70) }, "", Etat(manque: 5), false, Max);
            Assert.Equal(5, Assert.Single(plan.Actions).Montant);
        }

        [Fact]
        public void Vie_pleine_le_pain_reste_dans_le_sac_avec_le_message_du_jeu()
        {
            var plan = UsageObjets.Planifier(new[] { E(110, 12), E(139, 390) }, "", Etat(manque: 0), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.VieDejaPleine, plan.Refus);
        }

        [Fact]
        public void Pain_et_energie_l_energie_toujours_pleine_ne_bloque_pas_le_soin()
        {
            var plan = UsageObjets.Planifier(new[] { E(139, 390), E(110, 50) }, "", Etat(manque: 100), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(110, Assert.Single(plan.Actions).Effet.Effect);
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void En_combat_rien_ne_s_utilise()
        {
            var plan = UsageObjets.Planifier(new[] { E(110, 12) }, "", Etat(manque: 100), true, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.ImpossibleEnCombat, plan.Refus);
        }

        [Fact]
        public void La_potion_de_rappel_sert_toujours()
        {
            var plan = UsageObjets.Planifier(new[] { E(600, 0, 0, 1) }, "", Etat(), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(600, Assert.Single(plan.Actions).Effet.Effect);
        }

        [Theory]
        [InlineData("cs<25", 0, true)]
        [InlineData("cs<25", 24, true)]
        [InlineData("cs<25", 25, false)]
        [InlineData("cs<100", 99, true)]
        [InlineData("cs<100", 100, false)]
        public void Le_petit_parchemin_suit_sa_condition(string critere, int force, bool consomme)
        {
            var plan = UsageObjets.Planifier(new[] { E(607, 1) }, critere, Etat(force: force), false, Max);
            Assert.Equal(consomme, plan.Consomme);
            if (!consomme) Assert.Equal(MessageJeu.Caracteristiques, plan.Refus);
        }

        [Fact]
        public void Le_puissant_parchemin_s_arrete_au_plafond()
        {
            // Puissant Parchemin de Force : 2 à 102, plafond 100.
            var plan = UsageObjets.Planifier(new[] { E(607, 2, 102) }, "cs<100", Etat(force: 90), false, Max);
            Assert.Equal(10, Assert.Single(plan.Actions).Montant);

            // Un plafond réglé plus bas : au plafond, l'objet reste.
            plan = UsageObjets.Planifier(new[] { E(607, 1) }, "", Etat(force: 50, plafond: 50), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.Caracteristiques, plan.Refus);
        }

        [Fact]
        public void Le_pain_dore_refuse_au_dela_de_sa_condition()
        {
            var effets = new[] { E(610, 1), E(110, 20) };
            Assert.True(UsageObjets.Planifier(effets, "cv<5", Etat(manque: 10, vita: 4), false, Max).Consomme);
            var plan = UsageObjets.Planifier(effets, "cv<5", Etat(manque: 10, vita: 5), false, Max);
            Assert.False(plan.Consomme);
        }

        [Fact]
        public void Les_conditions_et_ou_et_inconnues()
        {
            var etat = Etat(force: 10, niveau: 30);
            Assert.Null(Criteres.Refus("", etat));
            Assert.Null(Criteres.Refus("PT!24006&PT!350", etat));   // inconnu : passe
            Assert.Null(Criteres.Refus("cs>50|PL>20", etat));       // une branche suffit
            Assert.Equal(MessageJeu.PasLeNiveau, Criteres.Refus("PL>40", etat));
            Assert.Equal(MessageJeu.Caracteristiques, Criteres.Refus("cs<5&PL>20", etat));
        }

        [Fact]
        public void Experience_et_xp_de_metier()
        {
            var plan = UsageObjets.Planifier(new[] { E(605, 2000) }, "", Etat(), false, Max);
            Assert.Equal(2000, Assert.Single(plan.Actions).Montant);

            plan = UsageObjets.Planifier(new[] { E(614, 0, 2, 100) }, "", Etat(), false, Max);   // Parchemin de Bûcheron
            Assert.Equal(100, Assert.Single(plan.Actions).Montant);
        }

        [Fact]
        public void Un_objet_sans_effet_connu_ne_part_pas_et_est_note()
        {
            // 620 (document) est traité depuis D1b-162 : l'exemple est un effet toujours sans traitement,
            // 4060 (corps) est traité depuis D1b-177 : l'exemple est un numéro qu'aucun traitement ne connaît (9998).
            var plan = UsageObjets.Planifier(new[] { E(9998, 17), E(981, 0) }, "", Etat(), false, Max);
            Assert.True(plan.SansEffetConnu);
            Assert.False(plan.Consomme);
            Assert.Equal(new[] { 9998 }, plan.Inconnus);

            // Un effet connu et un inconnu : le connu s'applique, l'inconnu est noté.
            // 237 (fée d'artifice) est traité depuis D1b-257 : l'exemple est 9998.
            plan = UsageObjets.Planifier(new[] { E(110, 10), E(9998, 0, 1810, 1) }, "", Etat(manque: 50), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(new[] { 9998 }, plan.Inconnus);
        }

        [Fact]
        public void Les_messages_de_caracteristique_sont_ceux_du_jeu()
        {
            Assert.Equal(10, MessageJeu.CaracteristiqueGagnee(10, 1).Id);   // force
            Assert.Equal(13, MessageJeu.CaracteristiqueGagnee(11, 1).Id);   // vitalité
            Assert.Equal(9, MessageJeu.CaracteristiqueGagnee(12, 1).Id);    // sagesse
            Assert.Equal(11, MessageJeu.CaracteristiqueGagnee(13, 1).Id);   // chance
            Assert.Equal(12, MessageJeu.CaracteristiqueGagnee(14, 1).Id);   // agilité
            Assert.Equal(14, MessageJeu.CaracteristiqueGagnee(15, 1).Id);   // intelligence
        }

        [Fact]
        public void Le_registre_connait_les_effets_de_base_et_l_aiguillage_la_route()
        {
            var connus = UsageObjets.Tous().Select(e => e.Effet).ToHashSet();
            foreach (int e in new[] { 110, 139, 600, 605, 606, 607, 608, 609, 610, 611, 612, 614 })
                Assert.Contains(e, connus);

            Aiguillage.Decouvrir();
            Assert.Contains(Aiguillage.Toutes(), r => r.Type == "iuu" && r.Prend == null);
        }

        // ─── Étape D1b-49 : potions de cité, sacs, boîtes, Touflage, « Utiliser plusieurs » ─────────

        private static void Donnees()
        {
            string f = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "objets_usage_essai_d1b49.json");
            System.IO.File.WriteAllText(f, "{\"referencias_mapa\":{\"189\":[217318404,395]}," +
                "\"grupos\":{\"43\":[[15478,-1,1,1],[13052,-1,90,90]],\"109\":[[1,1.0,1,1],[2,3.0,2,5]]}}");
            DonneesUsage.Charger(f);
        }

        [Fact]
        public void La_potion_de_cite_lit_la_reference_de_carte_du_client()
        {
            Donnees();
            Assert.Equal((217318404L, 395), DonneesUsage.Reference(189));   // Bonta : la Milice
            var plan = UsageObjets.Planifier(new[] { E(826, 0, 0, 189) }, "", Etat(), false, Max);
            Assert.True(plan.Consomme);
            Assert.Equal(826, Assert.Single(plan.Actions).Effet.Effect);

            // Référence inconnue : la potion reste dans le sac.
            plan = UsageObjets.Planifier(new[] { E(826, 0, 0, 99999) }, "", Etat(), false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
        }

        [Fact]
        public void Le_sac_donne_sa_quantite_et_le_don_simple_un_objet()
        {
            // Sac de blé : 209, DiceSide 50, Value 289.
            var plan = UsageObjets.Planifier(new[] { E(209, 0, 50, 289) }, "", Etat(), false, Max);
            Assert.Equal(50, Assert.Single(plan.Actions).Montant);
            // 193 : DiceNum = l'objet, un exemplaire.
            plan = UsageObjets.Planifier(new[] { E(193, 7425) }, "", Etat(), false, Max);
            Assert.Equal(1, Assert.Single(plan.Actions).Montant);
        }

        [Fact]
        public void La_potion_de_Touflage_ne_se_cumule_pas()
        {
            DisparaitEnMarchant.Declarer(9910, true);
            var sans = new EtatUsage(50, 0, new Dictionary<int, int>(), 100, m => 0);
            var avec = new EtatUsage(50, 0, new Dictionary<int, int>(), 100, m => m == 9910 ? 1 : 0);
            var plan = UsageObjets.Planifier(new[] { E(193, 9910), E(949, 0) }, "", sans, false, Max);
            Assert.True(plan.Consomme);
            plan = UsageObjets.Planifier(new[] { E(193, 9910), E(949, 0) }, "", avec, false, Max);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
            Assert.True(DisparaitEnMarchant.EnEst(9910));
        }

        [Fact]
        public void La_boite_donne_tout_ou_tire_un_seul_lot()
        {
            Donnees();
            var tout = EffetsSuite.Tirer(DonneesUsage.Groupe(43)!, () => 0.5, Max);
            Assert.Equal(new[] { (15478, 1L), (13052, 90L) }, tout);

            // Poids 1 et 3 : 0,1 tombe sur le premier, 0,9 sur le second (2 à 5).
            Assert.Equal(new[] { (1, 1L) }, EffetsSuite.Tirer(DonneesUsage.Groupe(109)!, () => 0.1, Max));
            Assert.Equal(new[] { (2, 5L) }, EffetsSuite.Tirer(DonneesUsage.Groupe(109)!, () => 0.9, Max));
            Assert.Equal(new[] { (2, 2L) }, EffetsSuite.Tirer(DonneesUsage.Groupe(109)!, () => 0.9, Min));

            var plan = UsageObjets.Planifier(new[] { E(222, 1, 0, 43) }, "", Etat(), false, Max);
            Assert.True(plan.Consomme);
            plan = UsageObjets.Planifier(new[] { E(222, 1, 0, 1) }, "", Etat(), false, Max);   // groupe disparu
            Assert.False(plan.Consomme);
        }

        [Fact]
        public void Utiliser_plusieurs_trouve_l_uid_quel_que_soit_l_ordre()
        {
            // Mesuré en jeu le 08/11/2026 (menu « Utilisation multiple », 3 sacs) : ivs { f1: uid, f2: quantité }.
            Assert.Equal((1000000061L, 3), ItemUseHandler.LirePlusieurs(Convert.FromHexString("08BD94EBDC031003"), u => u == 1000000061));
            // ivs { f1: 1000000046, f2: 5 } puis l'inverse.
            byte[] a = Convert.FromHexString("08AE94EBDC031005");
            Assert.Equal((1000000046L, 5), ItemUseHandler.LirePlusieurs(a, u => u == 1000000046));
            byte[] c = Convert.FromHexString("080510AE94EBDC03");
            Assert.Equal((1000000046L, 5), ItemUseHandler.LirePlusieurs(c, u => u == 1000000046));
            Assert.Equal((0L, 0), ItemUseHandler.LirePlusieurs(a, u => false));

            Aiguillage.Decouvrir();
            Assert.Contains(Aiguillage.Toutes(), r => r.Type == "ivs");
        }
    }
}
