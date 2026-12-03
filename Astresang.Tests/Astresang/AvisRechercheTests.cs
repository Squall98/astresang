using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Ajouts.AvisRecherche;
using Astresang.Server.Handlers;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Les avis de recherche (étape D1b-38) : le fichier des avis tiré du catalogue officiel, l'état
    /// d'un avis le long de la vraie quête (pris, capturé, livré), les liaisons du moteur des quêtes,
    /// le retour du recherché, la commande .avis et ses textes.
    /// </summary>
    [Collection("AvisRecherche")]
    public class AvisRechercheTests
    {
        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        private static CatalogueAvis Fichier()
            => CatalogueAvis.Lire(Path.Combine(Racine(), "datos", CatalogueAvis.Fichier));

        private static bool CatalogueQuetes => File.Exists(Paths.QuestsJson);

        private static QuestLog Journal(int niveau, out QuestCatalogue livre)
        {
            livre = new QuestCatalogue();
            int n = niveau;
            return new QuestLog(livre, () => n, () => 0);
        }

        // ─── Le fichier des avis ─────────────────────────────────────────────

        [Fact]
        public void Le_fichier_donne_les_avis_officiels_avec_leurs_deux_objectifs()
        {
            var cat = Fichier();
            Assert.True(cat.Tous.Count >= 75, $"{cat.Tous.Count} avis seulement");
            Assert.All(cat.Tous, a =>
            {
                Assert.NotEqual(a.ObjectifCapture, a.ObjectifLivraison);
                Assert.False(string.IsNullOrWhiteSpace(a.Nom));
                Assert.True(a.Niveau > 0);
            });
            Assert.Equal(cat.Tous.Count, cat.Tous.Select(a => a.Quete).Distinct().Count());

            // Culbutœuf (guide « On recherche Culbutoeuf ») : quête 1293, monstre 3402, prison de Frigost III.
            var culbu = cat.DeLaQuete(1293);
            Assert.NotNull(culbu);
            Assert.Equal(3402, culbu!.Monstre);
            Assert.Equal(108922368, culbu.CarteLivraison);
            Assert.NotEmpty(culbu.Cartes);
        }

        /// <summary>D1b-235 lot 17 : l'avis d'Atcham (1714) et le panneau de l'étable de Redolphe (862, pas un avis).</summary>
        [Fact]
        public void Atcham_et_le_panneau_de_l_etable_se_lisent()
        {
            var cat = Fichier();
            var atcham = cat.DeLaQuete(1714);
            Assert.NotNull(atcham);
            Assert.Equal(4329, atcham!.Monstre);
            Assert.Equal(130023937, atcham.CarteLivraison);
            Assert.Contains(cat.AffichesDe(1714), f => f.Carte == 161218564 && f.Element == 503193 && f.Document == 465);

            Assert.Null(cat.DeLaQuete(862));
            Assert.Contains(cat.AffichesDe(862), f => f.Carte == 66061059 && f.Element == 466192 && f.Document == 291);
        }

        [Fact]
        public void Le_catalogue_des_quetes_est_bien_lu_par_ces_tests()
        {
            // Les tests sur la vraie quête sortent sans rien dire si le catalogue manque : qu'il soit là quand le dépôt l'a.
            if (File.Exists(Path.Combine(Racine(), "datos", "quests_3.6.10.10.json"))) Assert.True(CatalogueQuetes);
        }

        [Fact]
        public void Chaque_avis_colle_a_sa_quete_du_catalogue()
        {
            if (!CatalogueQuetes) return;
            var livre = new QuestCatalogue();
            foreach (var a in Fichier().Tous)
            {
                var quete = livre.Of(a.Quete);
                Assert.NotNull(quete);
                Assert.Single(quete!.Steps);
                var objectifs = quete.Steps[0].Objectives.Select(o => o.Id).ToList();
                Assert.Contains(a.ObjectifCapture, objectifs);
                Assert.Contains(a.ObjectifLivraison, objectifs);
            }
        }

        [Fact]
        public void Un_fichier_absent_ou_abime_ne_donne_aucun_avis()
        {
            Assert.Empty(CatalogueAvis.Lire(Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}.json")).Tous);
            string f = Path.Combine(Path.GetTempPath(), $"abime-{Guid.NewGuid():N}.json");
            File.WriteAllText(f, "{ pas du json");
            try { Assert.Empty(CatalogueAvis.Lire(f).Tous); }
            finally { File.Delete(f); }
        }

        [Fact]
        public void Les_affiches_se_lisent_et_deviennent_des_elements_qui_donnent_l_avis()
        {
            string f = Path.Combine(Path.GetTempPath(), $"avis-{Guid.NewGuid():N}.json");
            File.WriteAllText(f, """
                { "affiches": [ { "carte": 111, "element": 222, "quete": 34 }, { "carte": 0, "element": 5, "quete": 34 } ],
                  "avis": [ { "quete": 34, "monstre": 9, "nom": "X", "niveau": 20, "objectif_capture": 1, "objectif_livraison": 2,
                              "carte_livraison": 0, "cartes": [ [ 5, 1, 2 ], 6 ] } ] }
                """);
            try
            {
                var cat = CatalogueAvis.Lire(f);
                var affiche = Assert.Single(cat.Affiches);
                Assert.Equal((111L, 222, 34), (affiche.Carte, affiche.Element, affiche.Quete));
                Assert.Equal(new[] { new CarteAvis(5, 1, 2), new CarteAvis(6, 0, 0) }, cat.Tous[0].Cartes);

                var liaisons = ReglesAvis.Liaisons(cat, _ => false);
                var clic = Assert.Single(liaisons, l => l.Kind == QuestBindingKind.Click);
                Assert.Equal(34, clic.Starts);
                Assert.Equal(new[] { (111L, 222) }, clic.Elements);
                Assert.True(clic.ObjectiveId < 0);   // ne ferme aucun objectif
            }
            finally { File.Delete(f); }
        }

        // ─── Les liaisons du moteur des quêtes ───────────────────────────────

        [Fact]
        public void Battre_le_recherche_ferme_la_capture_et_la_livraison_sans_carte_se_ferme_au_meme_combat()
        {
            var cat = new CatalogueAvis(new[]
            {
                new Avis(1, 100, "Avec carte", 10, 11, 12, 777, 1, 2, Array.Empty<string>(), Array.Empty<CarteAvis>()),
                new Avis(2, 200, "Sans carte", 10, 21, 22, 0, 0, 0, Array.Empty<string>(), Array.Empty<CarteAvis>()),
            });
            var livre = new QuestBindingBook();
            foreach (var l in ReglesAvis.Liaisons(cat, o => livre.Of(o) != null)) livre.Add(l);

            Assert.Equal((QuestBindingKind.Beat, 100), (livre.Of(11)!.Kind, livre.Of(11)!.MonsterId));
            Assert.Null(livre.Of(12));   // la livraison avec carte se fait en arrivant chez la milice
            Assert.Equal((QuestBindingKind.Beat, 200), (livre.Of(21)!.Kind, livre.Of(21)!.MonsterId));
            Assert.Equal((QuestBindingKind.Beat, 200), (livre.Of(22)!.Kind, livre.Of(22)!.MonsterId));
        }

        [Fact]
        public void Une_liaison_ecrite_a_la_main_n_est_pas_remplacee()
        {
            var cat = new CatalogueAvis(new[] { new Avis(1, 100, "X", 10, 11, 12, 777, 1, 2, Array.Empty<string>(), Array.Empty<CarteAvis>()) });
            Assert.Empty(ReglesAvis.Liaisons(cat, o => o == 11));
        }

        // ─── L'avis le long de la vraie quête ────────────────────────────────

        [Fact]
        public void Un_avis_pris_puis_capture_puis_livre_va_jusqu_a_la_fin_de_la_quete()
        {
            if (!CatalogueQuetes) return;
            var avis = Fichier().DeLaQuete(34);   // « On recherche … » d'Astrub, niveau > 9
            Assert.NotNull(avis);
            var log = Journal(50, out _);

            Assert.Equal(EtatAvis.Libre, ReglesAvis.Etat(log, avis!));
            Assert.NotNull(log.Start(avis!.Quete));
            Assert.Equal(EtatAvis.ACapturer, ReglesAvis.Etat(log, avis));
            Assert.True(ReglesAvis.Chasse(log, avis));
            Assert.False(ReglesAvis.LivreIci(log, avis, avis.CarteLivraison));   // pas encore capturé : rien à livrer

            Assert.True(log.Tick(avis.Quete, avis.ObjectifCapture).ObjectiveTicked);
            Assert.Equal(EtatAvis.ALivrer, ReglesAvis.Etat(log, avis));
            Assert.False(ReglesAvis.Chasse(log, avis));
            Assert.False(ReglesAvis.LivreIci(log, avis, avis.CarteLivraison + 1));   // une autre carte
            Assert.True(ReglesAvis.LivreIci(log, avis, avis.CarteLivraison));

            var fin = log.Tick(avis.Quete, avis.ObjectifLivraison);
            Assert.True(fin.QuestFinished);   // la quête finie paie sa récompense : la prime
            Assert.Equal(EtatAvis.Fini, ReglesAvis.Etat(log, avis));
            Assert.False(ReglesAvis.LivreIci(log, avis, avis.CarteLivraison));
        }

        [Fact]
        public void La_liste_ne_montre_que_les_avis_a_portee_et_pas_ceux_deja_pris()
        {
            if (!CatalogueQuetes) return;
            var cat = Fichier();
            var log = Journal(50, out _);
            var dispo = ReglesAvis.Disponibles(log, cat);
            Assert.Contains(dispo, a => a.Quete == 34);
            Assert.DoesNotContain(dispo, a => a.Quete == 29);   // niveau > 109
            Assert.Equal(dispo.OrderBy(a => a.Niveau).ThenBy(a => a.Quete).Select(a => a.Quete), dispo.Select(a => a.Quete));

            log.Start(34);
            Assert.DoesNotContain(ReglesAvis.Disponibles(log, cat), a => a.Quete == 34);
            Assert.Contains(ReglesAvis.EnCours(log, cat), a => a.Quete == 34);
        }

        // ─── Le retour du recherché et sa carte ──────────────────────────────

        [Fact]
        public void Battu_par_un_chasseur_il_se_cache_sinon_il_revient_tout_de_suite()
        {
            Assert.Equal(TimeSpan.FromMinutes(180), ReglesAvis.DelaiRetour(true, 180, 0));
            Assert.Equal(TimeSpan.Zero, ReglesAvis.DelaiRetour(false, 180, 0));
            Assert.Equal(TimeSpan.Zero, ReglesAvis.DelaiRetour(true, -5, 0));
        }

        [Fact]
        public void Il_ne_se_montre_que_sur_une_carte_utilisable_de_sa_zone()
        {
            var cartes = new[] { new CarteAvis(1, 0, 0), new CarteAvis(2, 0, 0), new CarteAvis(3, 0, 0) };
            Assert.Null(ReglesAvis.ChoisirCarte(cartes, _ => false, new Random(1)));
            for (int i = 0; i < 20; i++)
                Assert.Equal(2, ReglesAvis.ChoisirCarte(cartes, c => c == 2, new Random(i))!.Carte);
        }

        // ─── La commande .avis ──────────────────────────────────────────────

        [Fact]
        public void La_commande_avis_est_au_catalogue_pour_tous_les_joueurs()
        {
            var fiche = CommandHandler.Catalogue.Single(f => f.Nom == ".avis");
            Assert.Equal(CommandHandler.CategorieJoueurs, fiche.Categorie);
        }

        [Fact]
        public void Avis_dit_ou_en_est_le_recherche_sans_trahir_sa_case()
        {
            var cat = new CatalogueAvis(new[]
            {
                new Avis(34, 100, "Bandit", 20, 11, 12, 777, 5, -19, new[] { "Bois" }, new[] { new CarteAvis(9, 3, 4) }),
            });
            CatalogueAvis.Forcer(cat);
            ServiceAvis.Vider();
            try
            {
                var t = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);
                Assert.Equal(TextesAvis.Get("fr", "introuvable"), ServiceAvis.Presence(100, "fr", t, false));
                ServiceAvis.Declarer(100, new CarteAvis(9, 3, 4), -4_000_001, null);
                Assert.Equal(TextesAvis.Get("fr", "present"), ServiceAvis.Presence(100, "fr", t, false));
                Assert.Contains("[3,4]", ServiceAvis.Presence(100, "fr", t, true));
                ServiceAvis.Declarer(100, new CarteAvis(9, 3, 4), 0, t.AddMinutes(90));
                Assert.Contains("90", ServiceAvis.Presence(100, "fr", t, false));
            }
            finally
            {
                CatalogueAvis.Forcer(null);
                ServiceAvis.Vider();
            }
        }

        [Fact]
        public void Avis_liste_se_lit_par_pages()
        {
            if (!CatalogueQuetes) return;
            CatalogueAvis.Forcer(Fichier());
            try
            {
                var log = Journal(200, out _);
                int total = ReglesAvis.Disponibles(log, CatalogueAvis.Actuel).Count;
                Assert.True(total > 5);
                var page1 = ServiceAvis.LignesListe(log, "fr", 1, 5);
                Assert.Equal(1 + 5 + 1, page1.Count);   // titre, cinq avis, « et N autres »
                Assert.Contains(".avis liste 2", page1[^1]);
                var derniere = ServiceAvis.LignesListe(log, "fr", (total + 4) / 5, 5);
                Assert.DoesNotContain(".avis liste", derniere[^1]);

                log.Start(34);
                var enCours = ServiceAvis.LignesEnCours(log, "fr", DateTime.UtcNow, false);
                Assert.Contains(enCours, l => l.Contains("n° 34"));
            }
            finally { CatalogueAvis.Forcer(null); }
        }

        // ─── Les textes ─────────────────────────────────────────────────────

        [Fact]
        public void Les_textes_des_avis_sont_dans_le_fichier_dans_les_trois_langues()
        {
            string chemin = Path.Combine(Racine(), "datos", TextesAvis.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr").EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList();
            Assert.Equal(TextesAvis.Cles.OrderBy(n => n), fr);
            foreach (string langue in new[] { "es", "en" })
                Assert.Equal(fr, doc.RootElement.GetProperty(langue).EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList());

            TextesAvis.CheminForce = chemin;
            try
            {
                Assert.Equal("Vous livrez Bandit à la milice : la prime est à vous !", TextesAvis.Get("fr", "livre", "Bandit"));
                Assert.StartsWith("You hand Bandit", TextesAvis.Get("en", "livre", "Bandit"));
                Assert.StartsWith("Entregas a Bandit", TextesAvis.Get("es", "livre", "Bandit"));
            }
            finally { TextesAvis.CheminForce = null; }
        }

        [Fact]
        public void Sans_fichier_les_textes_des_avis_prennent_le_repli()
        {
            TextesAvis.CheminForce = Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}.json");
            try { Assert.Equal("Aucun avis de recherche n° 7.", TextesAvis.Get("de", "inconnu", 7)); }
            finally { TextesAvis.CheminForce = null; }
        }

        // ─── Les affiches des milices (étape D1b-104) ────────────────────────

        [Fact]
        public void Chaque_avis_a_son_affiche_sur_un_vrai_element_de_sa_salle()
        {
            var cat = Fichier();
            // D1b-235 lot 17 : 862 se prend au lien d'un panneau (étable de Redolphe) sans être un avis.
            var panneaux = new[] { 862 };
            Assert.Equal(cat.Tous.Select(a => a.Quete).OrderBy(q => q),
                         cat.Affiches.Select(f => f.Quete).Where(q => !panneaux.Contains(q)).Distinct().OrderBy(q => q));
            Assert.Equal(cat.Affiches.Count, cat.Affiches.Select(f => (f.Carte, f.Element)).Distinct().Count());

            // Chaque affiche est un élément de cette carte dans les données du client (sinon le jeu ne
            // peut pas la montrer cliquable), et porte le document de son avis.
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Racine(), "datos", "interactive_elements.json")));
            foreach (var f in cat.Affiches)
            {
                Assert.True(doc.RootElement.TryGetProperty(f.Carte.ToString(), out var elements), $"carte {f.Carte}");
                Assert.Contains(elements.EnumerateArray(), e => e.GetProperty("e").GetInt32() == f.Element);
                Assert.True(f.Document > 0, $"affiche {f.Element} sans document");
            }
            Assert.Equal(new[] { 11 }, cat.Affiches.Where(f => f.Carte == 192413706).GroupBy(f => f.Carte).Select(g => g.Count()));
            Assert.Contains(cat.Affiches, f => f.Carte == 192413706 && f.Element == 516009 && f.Quete == 34 && (f.X, f.Y) == (5, -19));
        }

        [Fact]
        public void Une_affiche_cliquee_donne_son_avis_et_le_reglage_peut_les_couper()
        {
            var cat = Fichier();
            var liaisons = ReglesAvis.Liaisons(cat, _ => false);
            var fouduglen = Assert.Single(liaisons, l => l.Kind == QuestBindingKind.Click && l.Elements.Contains((192413706L, 516009)));
            Assert.Equal(34, fouduglen.Starts);
            Assert.Equal(cat.Affiches.Count, liaisons.Count(l => l.Kind == QuestBindingKind.Click));

            Assert.DoesNotContain(ReglesAvis.Liaisons(cat, _ => false, avecAffiches: false), l => l.Kind == QuestBindingKind.Click);
        }

        [Fact]
        public void Avis_prendre_reste_au_staff_quand_l_avis_a_une_affiche()
        {
            Func<string, bool> staff = d => d == ServiceAvis.DroitPrendreDeDepart, joueur = _ => false;
            Assert.True(ReglesAvis.PeutPrendreParCommande(ServiceAvis.DroitPrendreDeDepart, true, staff));
            Assert.False(ReglesAvis.PeutPrendreParCommande(ServiceAvis.DroitPrendreDeDepart, true, joueur));
            Assert.True(ReglesAvis.PeutPrendreParCommande(ServiceAvis.DroitPrendreDeDepart, false, joueur));   // pas d'affiche : la commande reste
            Assert.True(ReglesAvis.PeutPrendreParCommande("", true, joueur));                                    // réglage vide : tout le monde

            var depart = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(ServiceAvis).Assembly), null,
                Astresang.Server.Reglages.Profil.Developpement);
            Assert.True(depart.Booleen(ServiceAvis.CleAffiches));
            Assert.Equal("quetes.modifier", depart.Valeur(ServiceAvis.CleDroitPrendre));
        }

        // ─── Le document de l'avis avant l'avis (étape D1b-135b, G147) ─────────────

        [Fact]
        public void Chaque_affiche_a_le_document_de_son_avis()
        {
            var f = Fichier();
            Assert.NotEmpty(f.Affiches);
            Assert.All(f.Affiches, a => Assert.True(a.Document > 0, $"affiche {a.Element} sans document"));
            // Relevé en jeu le 23/11 : l'affiche 516010 d'Astrub ouvre « On recherche Brumen Tinctorias ! » (document 68, avis 33).
            Assert.Contains(f.Affiches, a => a.Carte == 192413706 && a.Element == 516010 && a.Quete == 33 && a.Document == 68);
        }

        [Fact]
        public void Se_mettre_en_quete_seulement_apres_avoir_ouvert_ce_document_sur_cette_carte()
        {
            var lu = new DocumentAvis.DernierDocument { Quete = 33, Carte = 192413706 };
            Assert.True(DocumentAvis.BoutonPermis(lu, 33, 192413706));
            Assert.False(DocumentAvis.BoutonPermis(null, 33, 192413706));        // aucun document ouvert : ido forgé
            Assert.False(DocumentAvis.BoutonPermis(lu, 34, 192413706));          // un autre avis que celui lu
            Assert.False(DocumentAvis.BoutonPermis(lu, 33, 191105026));          // parti de la salle
            Assert.False(DocumentAvis.BoutonPermis(lu, 0, 192413706));
        }

        [Fact]
        public void Les_messages_iwo_et_ido_se_lisent()
        {
            byte[] iwo = Astresang.Server.Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Iwo,
                Astresang.Server.Network.Pb.New().Var(1, 526010).Var(2, 516010).Build());
            Assert.Equal(516010, DocumentAvis.ElementDe(iwo));
            byte[] ido = Astresang.Server.Network.ConnectionProtocol.Push(DocumentAvis.OpSeMettreEnQuete,
                Astresang.Server.Network.Pb.New().Var(1, 33).Build());
            Assert.Equal(33, DocumentAvis.QueteDe(ido));
            Assert.Equal(0, DocumentAvis.QueteDe(iwo));
        }

        [Fact]
        public void Le_document_d_abord_est_le_reglage_de_depart_et_declare_ses_deux_routes()
        {
            var depart = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(ServiceAvis).Assembly), null,
                Astresang.Server.Reglages.Profil.Developpement);
            Assert.True(depart.Booleen(DocumentAvis.CleDocument));
            var routes = new DocumentAvis().Messages().ToList();
            Assert.Equal(new[] { "iwo", "ido" }, routes.Select(r => r.Type).ToArray());
            Assert.All(routes, r => Assert.NotNull(r.Prend));
        }
    }
}
