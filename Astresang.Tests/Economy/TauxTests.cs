using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// La seule formule de cumul (cahier 4.3, S4.5, RF.37, MA.14, MA.15) : ses deux exemples écrits,
    /// l'événement, une source inscrite par un module, et ce qui reste hors du calcul.
    /// </summary>
    public class TauxTests
    {
        private static ServiceReglages Reglages(params (string Cle, string Valeur)[] changes)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            foreach (var (cle, valeur) in changes) Assert.True(s.Changer(cle, valeur, "essai").Ok, cle);
            return s;
        }

        private static SourceTaux Bonus(string nom, decimal pourcent, CoucheTaux couche = CoucheTaux.Personnel)
            => new(nom, couche, (gain, _) => gain is GainTaux.Xp or GainTaux.Butin or GainTaux.Capture ? pourcent : 0m);

        // ─── Les taux de départ (cahier 4.2) ────────────────────────────────────────────

        [Theory]
        [InlineData(1, 3)]
        [InlineData(49, 3)]
        [InlineData(50, 2)]
        [InlineData(200, 2)]
        public void L_XP_vaut_3_jusqu_au_niveau_49_puis_2(int niveau, double attendu)
        {
            var calcul = RegistreTaux.AvecLesSourcesDeBase().Calculer(GainTaux.Xp,
                new ContexteTaux { Niveau = niveau, Reglages = Reglages() });
            Assert.Equal((decimal)attendu, calcul.Total);
        }

        [Fact]
        public void Butin_kamas_et_metiers_ont_leurs_valeurs_de_depart()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, Reglages = Reglages() };
            Assert.Equal(1.5m, registre.Calculer(GainTaux.Butin, c).Total);
            Assert.Equal(1m, registre.Calculer(GainTaux.Kamas, c).Total);
            Assert.Equal(2m, registre.Calculer(GainTaux.XpMetier, c).Total);
        }

        // ─── Les deux exemples du cahier (4.3) ──────────────────────────────────────────

        [Fact]
        public void Exemple_x10_8_Ardent_potion_Emissaire_et_week_end()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("potion", 15));
            registre.Inscrire(Bonus("emissaire", 20));
            var c = new ContexteTaux
            {
                Niveau = 120, EtatMonstre = "ardent",
                Reglages = Reglages(("taux.evenement.xp", "2")),
            };

            var calcul = registre.Calculer(GainTaux.Xp, c);

            Assert.Equal(10.8m, calcul.Total);
            // La dernière couche est celle des malus de sanction (DP-21) : x1 sans sanction.
            Assert.Equal(new[] { 2m, 2m, 1.35m, 2m, 1m, 1m }, calcul.Couches.Select(x => x.Facteur));
            Assert.Equal(1080, registre.Appliquer(GainTaux.Xp, c, 100));
        }

        [Fact]
        public void Exemple_x6_la_somme_de_55_est_ramenee_au_plafond_de_50()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("potion", 15));
            registre.Inscrire(Bonus("emissaire", 20));
            registre.Inscrire(Bonus("recherche_en_equipe", 20));
            var c = new ContexteTaux { Niveau = 120, Reglages = Reglages(("taux.evenement.xp", "2")) };

            var calcul = registre.Calculer(GainTaux.Xp, c);

            Assert.Equal(6m, calcul.Total);
            var personnel = calcul.Couches.Single(x => x.Couche == CoucheTaux.Personnel);
            Assert.True(personnel.Plafonnee);
            Assert.Equal(3, personnel.Lignes.Count);
        }

        [Fact]
        public void Le_plafond_se_regle_et_ne_touche_pas_la_capture()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("gros", 80));
            var reglages = Reglages(("taux.plafond_personnel.butin", "60"));
            var c = new ContexteTaux { Niveau = 120, Reglages = reglages };

            Assert.Equal(1.5m * 1.6m, registre.Calculer(GainTaux.Butin, c).Total);
            Assert.Equal(1.8m, registre.Calculer(GainTaux.Capture, c).Total);
        }

        // ─── L'événement ────────────────────────────────────────────────────────────────

        [Fact]
        public void L_evenement_ne_compte_que_dans_ses_dates()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var reglages = Reglages(("taux.evenement.xp", "2"),
                                    ("taux.evenement.debut", "31/10/2026 18:00"),
                                    ("taux.evenement.fin", "02/11/2026 23:59"));
            decimal A(int j, int m, int h) => registre.Calculer(GainTaux.Xp, new ContexteTaux
            {
                Niveau = 120, Reglages = reglages, Maintenant = new DateTime(2026, m, j, h, 0, 0),
            }).Total;

            Assert.Equal(2m, A(31, 10, 17));
            Assert.Equal(4m, A(31, 10, 18));
            Assert.Equal(4m, A(1, 11, 12));
            Assert.Equal(2m, A(3, 11, 0));
        }

        [Fact]
        public void L_evenement_kamas_ne_touche_que_les_kamas()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, Reglages = Reglages(("taux.evenement.kamas", "3")) };
            Assert.Equal(3m, registre.Calculer(GainTaux.Kamas, c).Total);
            Assert.Equal(2m, registre.Calculer(GainTaux.Xp, c).Total);
        }

        // ─── La couche d'essai : un module inscrit sa source sans toucher au calcul ─────

        [Fact]
        public void Un_module_inscrit_sa_source_et_la_retire()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, Reglages = Reglages() };
            Assert.Equal(2m, registre.Calculer(GainTaux.Xp, c).Total);

            registre.Inscrire(new SourceTaux("couche_d_essai", CoucheTaux.Evenement, (_, _) => 1.5m));
            var calcul = registre.Calculer(GainTaux.Xp, c);
            Assert.Equal(3m, calcul.Total);
            Assert.Contains(calcul.Couches.Single(x => x.Couche == CoucheTaux.Evenement).Lignes,
                            l => l.Source == "couche_d_essai");

            registre.Inscrire(new SourceTaux("couche_d_essai", CoucheTaux.Evenement, (_, _) => 2m));
            Assert.Equal(4m, registre.Calculer(GainTaux.Xp, c).Total);

            registre.Retirer("couche_d_essai");
            Assert.Equal(2m, registre.Calculer(GainTaux.Xp, c).Total);
        }

        [Fact]
        public void Le_bonus_du_jour_est_prevu_vide_et_s_ajoute_aux_autres()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("potion", 15));
            Assert.Equal(2m * 1.15m, registre.Calculer(GainTaux.Xp,
                new ContexteTaux { Niveau = 120, Reglages = Reglages() }).Total);
            Assert.Equal(2m * 1.25m, registre.Calculer(GainTaux.Xp,
                new ContexteTaux { Niveau = 120, Reglages = Reglages(("taux.bonus_du_jour.xp", "10")) }).Total);
        }

        // ─── Les défis, à part ──────────────────────────────────────────────────────────

        [Fact]
        public void Les_defis_sont_une_couche_a_part_hors_plafond()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("gros", 80));
            var c = new ContexteTaux { Niveau = 120, DefisXp = 145, DefisButin = 145, Reglages = Reglages() };

            var calcul = registre.Calculer(GainTaux.Xp, c);

            Assert.Equal(2m * 1.5m * 2.45m, calcul.Total);
            Assert.Equal(2.45m, calcul.Couches.Single(x => x.Couche == CoucheTaux.Defis).Facteur);
        }

        [Fact]
        public void Les_defis_ne_touchent_pas_les_metiers()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, DefisXp = 50, DefisButin = 50, Reglages = Reglages() };
            Assert.Equal(2m, registre.Calculer(GainTaux.XpMetier, c).Total);
        }

        // ─── La chance d'un objet, les arrondis ─────────────────────────────────────────

        [Fact]
        public void La_chance_monte_et_s_arrete_a_100()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, Reglages = Reglages() };
            Assert.Equal(15.0, registre.Chance(GainTaux.Butin, c, 10.0), 6);
            Assert.Equal(100.0, registre.Chance(GainTaux.Butin, c, 80.0), 6);
        }

        [Fact]
        public void Une_quantite_s_arrondit_en_dessous_et_jamais_sous_zero()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, Reglages = Reglages() };
            Assert.Equal(1, registre.Appliquer(GainTaux.Butin, c, 1));
            Assert.Equal(0, registre.Appliquer(GainTaux.Xp, c, 0));
            Assert.Equal(0, registre.Appliquer(GainTaux.Xp, c, -5));
        }

        // ─── Les réglages ───────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("2", "2")]
        [InlineData("1,5", "1.5")]
        [InlineData("1-49:3;50-200:2", "1-49:3;50-200:2")]
        [InlineData(" 1 - 49 : 3 ; 50 - 200 : 1,5 ", "1-49:3;50-200:1.5")]
        public void Un_taux_s_ecrit_en_nombre_ou_en_tranches(string tape, string garde)
        {
            var r = Reglages().Definition("taux.xp");
            Assert.True(r.Normaliser(tape, out string valeur, out _));
            Assert.Equal(garde, valeur);
        }

        [Theory]
        [InlineData("beaucoup")]
        [InlineData("-1")]
        [InlineData("101")]
        [InlineData("1-49")]
        [InlineData("49-1:3")]
        [InlineData("1-49:3;40-60:2")]
        public void Un_taux_mal_ecrit_est_refuse(string tape)
            => Assert.False(Reglages().Definition("taux.xp").Normaliser(tape, out _, out _));

        [Fact]
        public void Le_taux_des_metiers_refuse_les_tranches()
            => Assert.False(Reglages().Definition("taux.xp_metier").Normaliser("1-49:3", out _, out _));

        [Fact]
        public void Un_niveau_hors_des_tranches_vaut_x1()
            => Assert.Equal(1m, ReglagesTaux.FacteurDe("1-49:3", 120));

        [Fact]
        public void Tous_les_taux_se_changent_et_s_annulent()
        {
            var s = Reglages();
            Assert.True(s.Changer("taux.butin", "3", "essai").Ok);
            Assert.Equal(3m, RegistreTaux.AvecLesSourcesDeBase().Calculer(GainTaux.Butin,
                new ContexteTaux { Niveau = 120, Reglages = s }).Total);
            Assert.True(s.RemettreParDefaut("taux.butin", "essai").Ok);
            Assert.Equal(1.5m, RegistreTaux.AvecLesSourcesDeBase().Calculer(GainTaux.Butin,
                new ContexteTaux { Niveau = 120, Reglages = s }).Total);
        }

        // ─── .taux ──────────────────────────────────────────────────────────────────────

        [Fact]
        public void Taux_montre_le_total_a_deux_niveaux()
        {
            var r = Reglages();
            var a49 = CommandesTaux.Lignes("", 49, 1, "fr", RegistreTaux.AvecLesSourcesDeBase(), r);
            var a50 = CommandesTaux.Lignes("", 50, 1, "fr", RegistreTaux.AvecLesSourcesDeBase(), r);

            Assert.Equal("<color=#7fd4ff><b>Vos taux au niveau 49</b></color>", a49[0]);
            Assert.Equal("<color=#ffffff><b>XP : x3</b></color>", a49[1]);
            Assert.Equal("<color=#ffffff><b>Butin : x1,5</b></color>", a49[2]);
            Assert.Equal("<color=#ffffff><b>XP : x2</b></color>", a50[1]);
        }

        [Fact]
        public void Taux_montre_chaque_couche_quand_il_y_en_a_plusieurs()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("potion", 35));
            var lignes = CommandesTaux.Lignes("", 120, 1, "fr", registre,
                Reglages(("taux.evenement.xp", "2"), ("taux.evenement.nom", "Week-end")));

            Assert.Equal(new[] { "<color=#ffffff><b>XP : x5,4</b></color>", "<color=#c9c9c9>   - serveur x2</color>", "<color=#c9c9c9>   - bonus personnels +35 %</color>", "<color=#c9c9c9>   - Week-end x2</color>" },
                         lignes.Skip(1).Take(4));
            Assert.Equal("<color=#ffffff><b>Butin : x2,02</b></color>", lignes[5]);
        }

        [Fact]
        public void Taux_dit_quand_le_plafond_est_atteint()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(Bonus("gros", 55));
            var lignes = CommandesTaux.Lignes("", 120, 1, "fr", registre, Reglages());
            Assert.Equal("<color=#ffffff><b>XP : x3</b></color>", lignes[1]);
            Assert.Equal("<color=#c9c9c9>   - bonus personnels +50 %, au plafond</color>", lignes[3]);
        }

        [Theory]
        [InlineData("0")]
        [InlineData("1890")]   // D1b-216 : 201 est un niveau Oméga permis ; 1890 dépasse la table du client
        [InlineData("beaucoup")]
        public void Taux_refuse_un_niveau_impossible(string reste)
        {
            var lignes = CommandesTaux.Lignes(reste, 49, 1, "fr", RegistreTaux.AvecLesSourcesDeBase(), Reglages());
            Assert.Single(lignes);
            Assert.StartsWith("Usage", lignes[0]);
        }

        [Fact]
        public void Taux_accepte_un_autre_niveau()
        {
            var lignes = CommandesTaux.Lignes("120", 49, 1, "fr", RegistreTaux.AvecLesSourcesDeBase(), Reglages());
            Assert.Equal("<color=#7fd4ff><b>Vos taux au niveau 120</b></color>", lignes[0]);
            Assert.Equal("<color=#ffffff><b>XP : x2</b></color>", lignes[1]);
        }

        [Fact]
        public void Taux_est_une_commande_de_tout_le_monde()
        {
            Assert.True(CommandesTaux.Connait(".taux"));
            Assert.True(CommandesTaux.Connait(".TAUX"));
            Assert.False(CommandesTaux.Connait(".tauxx"));
        }

        [Fact]
        public void Les_trois_langues_ont_les_memes_textes()
        {
            var cles = TextesTaux.Catalogue("fr").Keys.OrderBy(k => k).ToList();
            foreach (string langue in TextesTaux.Langues)
                Assert.Equal(cles, TextesTaux.Catalogue(langue).Keys.OrderBy(k => k));
        }

        [Fact]
        public void Un_facteur_s_ecrit_selon_la_langue()
        {
            Assert.Equal("1,5", TextesTaux.Facteur("fr", 1.5m));
            Assert.Equal("1,5", TextesTaux.Facteur("es", 1.5m));
            Assert.Equal("1.5", TextesTaux.Facteur("en", 1.5m));
        }

        // ─── Le branchement dans le combat, les métiers et les marchands ────────────────

        private static string Depot()
        {
            string? dossier = AppContext.BaseDirectory;
            while (dossier != null && !File.Exists(Path.Combine(dossier, "Astresang.sln")))
                dossier = Path.GetDirectoryName(dossier);
            return dossier ?? throw new InvalidOperationException("Dépôt introuvable.");
        }

        private static string Source(string chemin)
            => File.ReadAllText(Path.Combine(Depot(), "Astresang.Server", chemin));

        [Fact]
        public void Le_combat_ne_calcule_ses_gains_que_par_le_registre()
        {
            string code = Source(Path.Combine("Handlers", "FightRewards.cs"));
            // Monstre par monstre, avec le monstre et la carte (bonus de l'Almanax, étape D1b-36).
            Assert.Contains("RegistreTaux.Actuel.Appliquer(GainTaux.Xp, taux with { Monstre = m.MonsterId, Carte = fight.RoleplayMapId }", code);
            Assert.Contains("RegistreTaux.Actuel.Appliquer(GainTaux.Kamas, taux, 10L + (m.Level * 5L))", code);
            // Le butin : un seul appel, TirageButin, qui passe par le registre (étape D1a-24).
            Assert.Equal(1, code.Split("Managers.TirageButin.Chance(RegistreTaux.Actuel").Length - 1);
            Assert.DoesNotContain("new Random", code);
            Assert.Contains("registre.Chance(GainTaux.Butin", Source(Path.Combine("Managers", "TirageButin.cs")));
            Assert.DoesNotContain("ConElExtra", code);
        }

        [Fact]
        public void La_monnaie_ne_tombe_plus_tant_que_l_interrupteur_est_coupe()
        {
            string code = Source(Path.Combine("Handlers", "FightRewards.cs"));
            Assert.Contains("if (Managers.Vendors.MonnaieActive)", code);
            Assert.False(Reglages().Booleen(Vendors.ClaveMonnaie));
        }

        [Fact]
        public void L_horloge_enregistree_n_est_plus_rejouee_a_l_entree_en_jeu()
        {
            string code = Source(Path.Combine("Network", "WorldEntry.cs"));
            int i = code.IndexOf("ConnectionProtocol.ReadPayload(frame, Op.Lqu) != null)", StringComparison.Ordinal);
            Assert.True(i >= 0);
            Assert.Contains("toSend = ConnectionProtocol.BuildMapClock();", code.Substring(i, 200));
        }

        [Fact]
        public void La_fenetre_de_niveau_ne_s_ouvre_qu_en_montant()
        {
            string code = Source(Path.Combine("Handlers", "CommandHandler.cs"));
            int i = code.IndexOf("ConnectionProtocol.BuildLevelUp(newLevel)", StringComparison.Ordinal);
            // D1b-50 : en baissant, kua part seulement si le réglage le dit (le mod pose alors le niveau sans
            // ouvrir la fenêtre, patch NiveauBaisse) ; sans réglage, la fenêtre ne s'ouvre toujours qu'en montant.
            Assert.Contains("DoitEnvoyerKua(oldLevel, newLevel,", code.Substring(i - 300, 300));
            Assert.True(CommandHandler.DoitEnvoyerKua(49, 50, false));
            Assert.False(CommandHandler.DoitEnvoyerKua(50, 49, false));
        }

        [Fact]
        public void Les_metiers_passent_par_le_taux()
        {
            var jobs = new Dictionary<int, JobExperience.Progress>();
            JobExperience.Add(jobs, 2, JobExperience.PerGather, out var progres);
            Assert.Equal(JobExperience.PerGather * ReglagesServeur.Actuel.Entier("taux.xp_metier"), progres.Experience);
        }
    }
}
