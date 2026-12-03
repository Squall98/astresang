using System;
using System.IO;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Reglages
{
    /// <summary>Les tests qui changent les réglages de tout le serveur : seuls, jamais en même temps qu'un autre.</summary>
    [CollectionDefinition("Réglages du serveur", DisableParallelization = true)]
    public class CollectionReglagesDuServeur { }

    /// <summary>
    /// Le catalogue réel et les réglages de test remis à l'officiel (D1a-06, DV.37) : kamas et
    /// parchemins de départ, prix des PNJ, loterie, remise à zéro, titres et ornements.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class ReglagesDuJeuTests
    {
        private static ServiceReglages Reel(Profil profil = Profil.Developpement, MagasinReglages? m = null)
            => new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), m, profil);

        /// <summary>Fait tourner un bout de test avec ces réglages, puis remet ceux de départ.</summary>
        private static void Avec(Action<ServiceReglages> regler, Action essai)
        {
            var s = Reel();
            regler(s);
            ReglagesServeur.Remplacer(s);
            try { essai(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void Le_catalogue_reel_se_charge_et_ses_valeurs_de_depart_sont_les_officielles()
        {
            var s = Reel();
            Assert.Equal("0", s.Valeur("depart.kamas"));
            Assert.Equal("0", s.Valeur("depart.points_parchemin"));
            Assert.Equal("officiel", s.Valeur("pnj.prix"));
            Assert.Equal("false", s.Valeur("loterie.active"));
            Assert.Equal("1", s.Valeur("loterie.tirages_par_jour"));
            Assert.Equal("0", s.Valeur("caracteristiques.remise_prix"));
            // Coupés depuis D1b-39 : le jeu retient les zaaps découverts et les titres gagnés.
            Assert.Equal("false", s.Valeur("titres.tous_d_office"));
            Assert.Equal("false", s.Valeur("ornements.tous_d_office"));
            Assert.Equal("false", s.Valeur("zaaps.tous_decouverts"));
            Assert.True(s.Definition("zaaps.tous_decouverts").Branche);
            Assert.True(s.Definition("titres.tous_d_office").Branche);
            Assert.True(s.Definition("ornements.tous_d_office").Branche);
        }

        [Fact]
        public void Chaque_ancienne_valeur_de_test_est_dangereuse_en_production()
        {
            var dev = Reel();
            Assert.True(dev.Changer("depart.kamas", "1000000", "test").Ok);
            Assert.True(dev.Changer("depart.points_parchemin", "100", "test").Ok);
            Assert.True(dev.Changer("pnj.prix", "tournoi", "test").Ok);
            Assert.True(dev.Changer("loterie.active", "oui", "test").Ok);
            Assert.True(dev.Changer("loterie.tirages_par_jour", "0", "test").Ok);
            Assert.True(dev.Changer("titres.tous_d_office", "oui", "test").Ok);
            Assert.True(dev.Changer("ornements.tous_d_office", "oui", "test").Ok);
            Assert.True(dev.Changer("zaaps.tous_decouverts", "oui", "test").Ok);
            // D1b-165 : coupés au départ, rallumés ici comme les autres anciennes valeurs de test.
            Assert.True(dev.Changer("comptes.creation_launcher", "oui", "test").Ok);
            Assert.True(dev.Changer("comptes.launcher_ancien_chemin", "oui", "test").Ok);

            var cles = dev.Dangereux().Select(d => d.Reglage.Cle).ToList();
            Assert.Equal(new[]
            {
                "comptes.creation_launcher", "comptes.launcher_ancien_chemin", "depart.kamas", "depart.points_parchemin", "loterie.active", "loterie.tirages_par_jour",
                "ornements.tous_d_office", "pnj.prix", "titres.tous_d_office", "zaaps.tous_decouverts",
            }, cles);
        }

        [Fact]
        public void Un_serveur_neuf_en_production_demarre_avec_les_valeurs_de_depart()
        {
            // D1b-39 : titres, ornements et zaaps coupés d'office ; D1b-165 : les deux réglages des comptes aussi
            // en production (un serveur neuf en production refusait de démarrer sans réglage posé).
            Reel(Profil.Production).VerifierAuDemarrage();
            Assert.Equal("false", Reel(Profil.Production).Valeur("comptes.creation_launcher"));
            Assert.Equal("false", Reel(Profil.Production).Valeur("comptes.launcher_ancien_chemin"));
        }

        [Fact]
        public void En_developpement_l_ancienne_fenetre_du_launcher_garde_son_acces()
        {
            // Relecture D1b-184 : la nouvelle fenêtre est seulement celle par défaut, l'ancienne reste disponible.
            // Elle entre par l'ancien chemin (/api/entrar, crear-cuenta) : ouvert au départ en développement.
            Assert.Equal("true", Reel().Valeur("comptes.creation_launcher"));
            Assert.Equal("true", Reel().Valeur("comptes.launcher_ancien_chemin"));
            Reel().VerifierAuDemarrage();
        }

        [Fact]
        public void Le_refus_de_demarrer_donne_la_commande_qui_remet_la_valeur_sure()
        {
            // Relecture D1b-184 (point 4) : une valeur dangereuse déjà enregistrée bloque toujours la production,
            // mais le message dit quoi taper ; le panel ne s'ouvre pas sur un serveur arrêté.
            using var b = new BaseJetable();
            Assert.True(Reel(m: b.Magasin()).Changer("comptes.launcher_ancien_chemin", "oui", "test").Ok);
            var refus = Assert.Throws<RefusDeDemarrage>(Reel(Profil.Production, b.Magasin()).VerifierAuDemarrage);
            Assert.Equal(new[] { "comptes.launcher_ancien_chemin" }, refus.Cles);
            Assert.Contains("--reglage comptes.launcher_ancien_chemin=false", refus.Message);
            Assert.Contains("profil.json", refus.Message);
        }

        [Fact]
        public void L_argument_reglage_remet_la_valeur_sure_et_la_production_demarre()
        {
            using var b = new BaseJetable();
            Assert.True(Reel(m: b.Magasin()).Changer("comptes.creation_launcher", "oui", "test").Ok);
            Assert.True(Reel(m: b.Magasin()).Changer("comptes.launcher_ancien_chemin", "oui", "test").Ok);

            var prod = Reel(Profil.Production, b.Magasin());
            var lignes = ChargementReglages.AppliquerArguments(prod, new[]
            {
                "--autre", "--reglage", "comptes.creation_launcher=false", "--reglage=comptes.launcher_ancien_chemin=non",
            });
            Assert.Equal(2, lignes.Count);
            prod.VerifierAuDemarrage();
            Assert.Equal("false", Reel(Profil.Production, b.Magasin()).ValeurEnregistree("comptes.launcher_ancien_chemin"));
            Assert.Contains(prod.Historique(5), l => l.Cle == "comptes.creation_launcher" && l.Qui == ChargementReglages.QuiLigneDeCommande);
        }

        [Fact]
        public void L_argument_reglage_ne_met_jamais_une_valeur_dangereuse_en_production()
        {
            using var b = new BaseJetable();
            var prod = Reel(Profil.Production, b.Magasin());
            var lignes = ChargementReglages.AppliquerArguments(prod, new[] { "--reglage", "comptes.launcher_ancien_chemin=true", "--reglage", "sans-egal" });
            Assert.Equal(2, lignes.Count);
            Assert.All(lignes, l => Assert.Contains("refus", l));
            Assert.Equal("false", prod.Valeur("comptes.launcher_ancien_chemin"));
            prod.VerifierAuDemarrage();
        }

        [Fact]
        public void Production_refuse_si_un_reglage_des_comptes_est_rallume()
        {
            foreach (string cle in new[] { "comptes.creation_launcher", "comptes.launcher_ancien_chemin" })
            {
                using var b = new BaseJetable();
                Assert.True(Reel(m: b.Magasin()).Changer(cle, "oui", "test").Ok);
                var refus = Assert.Throws<RefusDeDemarrage>(Reel(Profil.Production, b.Magasin()).VerifierAuDemarrage);
                Assert.Equal(new[] { cle }, refus.Cles);
            }
        }

        [Fact]
        public void Production_prete_avec_les_valeurs_de_depart_des_trois()
        {
            using var b = new BaseJetable();
            var dev = Reel(m: b.Magasin());
            dev.Changer("comptes.creation_launcher", "non", "test");
            dev.Changer("comptes.launcher_ancien_chemin", "non", "test");
            Reel(Profil.Production, b.Magasin()).VerifierAuDemarrage();
        }

        [Fact]
        public void Production_refuse_si_l_un_des_trois_est_rallume()
        {
            using var b = new BaseJetable();
            var dev = Reel(m: b.Magasin());
            dev.Changer("comptes.creation_launcher", "non", "test");
            dev.Changer("comptes.launcher_ancien_chemin", "non", "test");
            dev.Changer("zaaps.tous_decouverts", "oui", "test");
            var refus = Assert.Throws<RefusDeDemarrage>(Reel(Profil.Production, b.Magasin()).VerifierAuDemarrage);
            Assert.Equal(new[] { "zaaps.tous_decouverts" }, refus.Cles);
        }

        [Fact]
        public void Production_prete_quand_les_trois_sont_coupes()
        {
            using var b = new BaseJetable();
            var dev = Reel(m: b.Magasin());
            dev.Changer("titres.tous_d_office", "non", "test");
            dev.Changer("ornements.tous_d_office", "non", "test");
            dev.Changer("zaaps.tous_decouverts", "non", "test");
            dev.Changer("comptes.creation_launcher", "non", "test");
            dev.Changer("comptes.launcher_ancien_chemin", "non", "test");
            Reel(Profil.Production, b.Magasin()).VerifierAuDemarrage();
        }

        [Fact]
        public void Un_personnage_neuf_part_avec_0_kama_et_0_parchemin_sauf_reglage()
        {
            Assert.Equal(0, CharacterCreationHandler.StartingKamas);
            Assert.Equal(0, CharacterCreationHandler.StartingScrolls);
            Avec(s => { s.Changer("depart.kamas", "250", "test"); s.Changer("depart.points_parchemin", "101", "test"); }, () =>
            {
                Assert.Equal(250, CharacterCreationHandler.StartingKamas);
                Assert.Equal(101, CharacterCreationHandler.StartingScrolls);
            });
        }

        [Fact]
        public void Les_PNJ_vendent_au_prix_du_jeu_sauf_en_mode_tournoi()
        {
            const int gid = 987654321;
            try
            {
                NpcShops.SetForTests(gid, measured: 1, official: 500);
                Assert.Equal(500, NpcShops.PriceOf(gid, official: true));
                Assert.Equal(1, NpcShops.PriceOf(gid, official: false));
                Assert.Equal(500, NpcShops.PriceOf(gid));                     // la valeur de départ : officiel

                Avec(s => s.Changer("pnj.prix", "tournoi", "test"), () => Assert.Equal(1, NpcShops.PriceOf(gid)));

                // Un objet sans prix dans le jeu (0) garde le prix mesuré.
                NpcShops.SetForTests(gid, measured: 7, official: 0);
                Assert.Equal(7, NpcShops.PriceOf(gid, official: true));
                // Rien du tout : un kama, comme avant.
                NpcShops.SetForTests(gid, measured: null, official: null);
                Assert.Equal(NpcShops.DefaultPrice, NpcShops.PriceOf(gid, official: true));
            }
            finally
            {
                NpcShops.SetForTests(gid, null, null);
            }
        }

        [Fact]
        public void La_loterie_est_coupee_au_depart_puis_limitee_a_un_tirage_par_jour()
        {
            Lottery.ForgetDraws();
            var jour = new DateTime(2026, 10, 28, 15, 0, 0);
            Assert.Contains("apagada", Lottery.Refusal(1, jour));

            Avec(s => s.Changer("loterie.active", "oui", "test"), () =>
            {
                Assert.Null(Lottery.Refusal(1, jour));
                Assert.NotNull(Lottery.Refusal(1, jour.AddHours(2)));          // deuxième tirage du jour
                Assert.Null(Lottery.Refusal(2, jour));                         // un autre personnage
                Assert.Null(Lottery.Refusal(1, jour.AddDays(1)));              // le lendemain
            });

            Avec(s => { s.Changer("loterie.active", "oui", "test"); s.Changer("loterie.tirages_par_jour", "0", "test"); }, () =>
            {
                for (int i = 0; i < 20; i++) Assert.Null(Lottery.Refusal(3, jour));
            });
            Lottery.ForgetDraws();
        }

        [Fact]
        public void Titres_et_ornements_d_office_suivent_leur_reglage()
        {
            Titles.Initialize();
            int titres = Titles.Catalogue.Count, ornements = Titles.CatalogueOrnements.Count;
            // Sans personnage en session : coupés, rien ; allumés, tout le catalogue.
            Assert.Empty(Titles.All);
            Assert.Empty(Titles.AllOrnaments);
            Assert.True(Titles.HasTitle(Wardrobe.None));                      // « aucun titre » reste permis
            if (titres > 0) Assert.False(Titles.HasTitle(1));
            Avec(s => { s.Changer("titres.tous_d_office", "oui", "test"); s.Changer("ornements.tous_d_office", "oui", "test"); }, () =>
            {
                Assert.Equal(titres, Titles.All.Count);
                Assert.Equal(ornements, Titles.AllOrnaments.Count);
            });
        }
    }

    /// <summary>Le profil d'une copie : profil.json, ou deviné par l'écoute du réseau [S9.16].</summary>
    public class ProfilServeurTests
    {
        [Fact]
        public void Sans_fichier_le_profil_suit_l_ecoute_du_reseau()
        {
            using var b = new BaseJetable();
            Directory.CreateDirectory(b.Dossier);
            Assert.Equal(Profil.Developpement, ProfilServeur.Lire(b.Dossier, ecouteToutLeReseau: false, out _));
            Assert.Equal(Profil.Production, ProfilServeur.Lire(b.Dossier, ecouteToutLeReseau: true, out string origine));
            Assert.Contains("tout le réseau", origine);
        }

        [Theory]
        [InlineData("{ \"profil\": \"production\" }", Profil.Production)]
        [InlineData("{ \"profil\": \"développement\" }", Profil.Developpement)]
        [InlineData("{ \"profil\": \"dev\" }", Profil.Developpement)]
        public void Le_fichier_dit_le_profil_meme_si_le_serveur_ecoute_tout(string json, Profil attendu)
        {
            using var b = new BaseJetable();
            Directory.CreateDirectory(b.Dossier);
            File.WriteAllText(Path.Combine(b.Dossier, ProfilServeur.NomDuFichier), json);
            Assert.Equal(attendu, ProfilServeur.Lire(b.Dossier, ecouteToutLeReseau: true, out _));
        }

        [Theory]
        [InlineData("{ profil: production")]
        [InlineData("{ \"profil\": \"test\" }")]
        [InlineData("[]")]
        public void Un_fichier_mal_ecrit_arrete_le_demarrage(string json)
        {
            using var b = new BaseJetable();
            Directory.CreateDirectory(b.Dossier);
            File.WriteAllText(Path.Combine(b.Dossier, ProfilServeur.NomDuFichier), json);
            Assert.Throws<InvalidOperationException>(() => ProfilServeur.Lire(b.Dossier, false, out _));
        }
    }

    /// <summary>La commande .reglage, sans réseau.</summary>
    public class CommandesReglagesTests
    {
        private static ServiceReglages Service(BaseJetable b)
            => new(ServiceReglagesTests.Catalogue(), b.Magasin(), Profil.Developpement);

        [Fact]
        public void Changer_voir_puis_annuler_par_la_commande()
        {
            using var b = new BaseJetable();
            var s = Service(b);

            string change = Assert.Single(CommandesReglages.Reglage("depart.kamas 500", "staff", s));
            Assert.Contains("(départ) -> 500", change);
            Assert.Contains("appliqué", change);

            Assert.Contains(CommandesReglages.Reglage("depart.kamas", "staff", s), l => l.StartsWith("depart.kamas = 500"));
            string histo = Assert.Single(CommandesReglages.Reglage("historique", "staff", s));
            Assert.Contains("n°1", histo);

            Assert.Contains("Refusé", Assert.Single(CommandesReglages.Reglage("depart.kamas beaucoup", "staff", s)));
            Assert.Contains("500 -> (départ)", Assert.Single(CommandesReglages.Reglage("annuler 1", "staff", s)));
            Assert.Equal(0, s.Entier("depart.kamas"));
            Assert.Contains("Aucun réglage", Assert.Single(CommandesReglages.Reglage("pas.un.reglage 3", "staff", s)));
        }

        [Fact]
        public void Le_resume_dit_le_profil_et_ce_qui_attend_un_redemarrage()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            s.Changer("module.songes.actif", "non", "staff");
            var lignes = CommandesReglages.Reglage("", "staff", s);
            Assert.Contains(lignes, l => l.Contains("DÉVELOPPEMENT"));
            Assert.Contains(lignes, l => l.Contains("En attente d'un redémarrage : module.songes.actif"));
            Assert.Contains(CommandesReglages.Reglage("liste modules", "staff", s), l => l.Contains("au redémarrage"));
        }

        [Theory]
        [InlineData("28/10 14:30", 10, 14)]
        [InlineData("28/10/2026 9:05", 10, 9)]
        public void Un_instant_se_tape_jour_mois_heure(string texte, int mois, int heure)
        {
            Assert.True(CommandesReglages.LireInstant(texte, out DateTime t));
            Assert.Equal(28, t.Day);
            Assert.Equal(mois, t.Month);
            Assert.Equal(heure, t.Hour);
            Assert.False(CommandesReglages.LireInstant("hier", out _));
        }

        [Fact]
        public void Les_mots_de_la_commande_sont_reconnus()
        {
            Assert.True(CommandesReglages.Connait(".reglage"));
            Assert.True(CommandesReglages.Connait(".REDEMARRAGE"));
            Assert.False(CommandesReglages.Connait(".kamas"));
        }
    }
}
