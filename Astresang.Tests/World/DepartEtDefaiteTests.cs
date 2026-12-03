using System;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Le départ du joueur, le retour après une défaite et le niveau maximum (étape D1a-20).
    /// </summary>
    public class DepartEtDefaiteTests
    {
        private static ServiceReglages Reel()
            => new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);

        [Fact]
        public void Les_valeurs_de_depart_sont_celles_du_cahier()
        {
            var s = Reel();
            Assert.Equal(ReglagesDepart.KitAlterya, s.Valeur("depart.kit"));   // D1b-261a (DV.199)
            Assert.Equal("154010371", s.Valeur("depart.carte"));
            Assert.Equal("50", s.Valeur("defaite.pv_pourcent"));
            Assert.Equal("sauvegarde", s.Valeur("defaite.retour"));
            Assert.Equal("entree", s.Valeur("defaite.retour_donjon"));
            Assert.Equal("1889", s.Valeur("niveau.maximum"));   // D1b-216 : niveaux Oméga ouverts
        }

        [Fact]
        public void Les_reponses_du_29_11_sont_les_valeurs_de_depart()
        {
            // D1b-261a : DV.192 (quêtes sans phrase offertes à l'ouverture), DV.198 (PIN coupé), DV.199 (kit d'Altérya),
            // DV.200 (cinq personnages par compte, comme l'officiel).
            var s = Reel();
            Assert.Equal("true", s.Valeur(Astresang.Server.Managers.Quests.ReglageSansPhrase));
            Assert.Equal("false", s.Valeur("pin.actif"));
            Assert.Equal("true", s.Valeur("pin.obligatoire"));
            Assert.Equal(ReglagesDepart.KitAlterya, s.Valeur("depart.kit"));
            Assert.Equal("5", s.Valeur("personnages.max_par_compte"));
            var prod = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Production);
            Assert.Equal("false", prod.Valeur("pin.actif"));
            prod.VerifierAuDemarrage();   // un serveur neuf en production démarre avec le PIN coupé
        }

        [Fact]
        public void Le_kit_se_lit_sans_faute_ni_doublon()
        {
            var kit = CharacterCreationHandler.LeerElKit(" 10207, 10784,abc,,-3,10784 ");
            Assert.Equal(new[] { 10207, 10784 }, kit.Select(i => i.Gid).ToArray());
            Assert.All(kit, i => Assert.Equal(Equipment.Bag, i.Slot));
            Assert.Empty(CharacterCreationHandler.LeerElKit(""));
        }

        [Theory]
        [InlineData(100, 50, 50)]
        [InlineData(55, 50, 27)]
        [InlineData(1, 50, 1)]
        [InlineData(3000, 1, 30)]
        [InlineData(10, 1, 1)]
        public void Un_vaincu_garde_son_pourcentage_et_au_moins_un_pv(int maximum, int pourcent, int attendu)
            => Assert.Equal(attendu, VieJoueur.PvApresDefaite(maximum, pourcent));

        [Fact]
        public void La_vie_remonte_d_un_point_par_tick_et_pas_plus_que_ce_qui_manque()
        {
            var depart = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(100, VieJoueur.Manquante(100, depart, depart));
            Assert.Equal(98, VieJoueur.Manquante(100, depart, depart.AddSeconds(1)));
            Assert.Equal(0, VieJoueur.Manquante(100, depart, depart.AddHours(1)));
            // Compteur arrêté (en combat) : rien ne remonte.
            Assert.Equal(100, VieJoueur.Manquante(100, default, depart.AddHours(1)));
        }

        [Fact]
        public void Hors_donjon_on_revient_au_point_de_sauvegarde_ou_a_defaut_a_la_carte_de_depart()
        {
            Assert.Equal(new RetourDefaite.Lieu(500, 7), RetourDefaite.Choisir("sauvegarde", 0, 500, 7, 900));
            Assert.Equal(new RetourDefaite.Lieu(900, 0), RetourDefaite.Choisir("sauvegarde", 0, 0, 0, 900));
            Assert.Equal(new RetourDefaite.Lieu(900, 0), RetourDefaite.Choisir("depart", 0, 500, 7, 900));
            Assert.Equal(0, RetourDefaite.Choisir("sur_place", 0, 500, 7, 900).Carte);
        }

        [Fact]
        public void En_donjon_on_revient_a_l_entree_ou_a_ce_qui_est_regle()
        {
            Assert.Equal(new RetourDefaite.Lieu(300, 0), RetourDefaite.Choisir("entree", 300, 500, 7, 900));
            // Un donjon sans entrée connue : le point de sauvegarde, plutôt que rester enfermé.
            Assert.Equal(new RetourDefaite.Lieu(500, 7), RetourDefaite.Choisir("entree", 0, 500, 7, 900));
            Assert.Equal(new RetourDefaite.Lieu(500, 7), RetourDefaite.Choisir("sauvegarde", 300, 500, 7, 900));
            Assert.Equal(0, RetourDefaite.Choisir("sur_place", 300, 500, 7, 900).Carte);
        }

        [Theory]
        [InlineData(100, 50, 1000, 200, 5000, 100)]    // loin du plafond : tout entre
        [InlineData(100, 199, 4950, 200, 5000, 50)]    // à cheval : juste de quoi l'atteindre
        [InlineData(100, 200, 5000, 200, 5000, 0)]     // au plafond : plus rien
        [InlineData(100, 354, 99999, 200, 5000, 0)]    // au-dessus (plafond baissé) : rien, et rien de repris
        [InlineData(0, 50, 1000, 200, 5000, 0)]
        public void Le_niveau_maximum_arrete_l_experience(long cuanta, int nivel, long xp, int maximo, long suelo, long attendu)
            => Assert.Equal(attendu, Experiencia.LoQueCabe(cuanta, nivel, xp, maximo, suelo));

        [Fact]
        public void Les_niveaux_omega_sont_ouverts_jusqu_a_la_table_du_client()
        {
            // D1b-216 (DV.166) : plus « dangereux » au-delà de 200 ; départ et maximum au dernier niveau de la table.
            var reglage = new ReglagesDepart().Declarer().Single(r => r.Cle == "niveau.maximum");
            Assert.Null(reglage.Dangereux);
            Assert.Equal("1889", reglage.Defaut);
            Assert.Equal(1889, reglage.Max);
        }
    }

    /// <summary>À part : le registre des éléments est commun, comme les autres tests qui le chargent.</summary>
    [Collection("MapManager")]
    public class ZaapSauvegardeTests
    {
        [Fact]
        public void Tout_zaap_propose_d_utiliser_et_de_sauvegarder()
        {
            Interactives.Initialize();
            InteractiveRegistry.Initialize();

            var zaap = InteractiveRegistry.OnMap(ReglagesDepart.CarteIncarnam)
                .Single(i => i.Actions.Any(a => a.Kind == InteractiveActionKind.Zaap));
            Assert.Equal(new[] { Interactives.UseSkill, PointDeSauvegarde.Skill },
                         zaap.Actions.Select(a => a.SkillId).ToArray());
            Assert.Equal(2, zaap.Actions.Select(a => a.SkillInstanceId).Distinct().Count());
        }
    }
}
