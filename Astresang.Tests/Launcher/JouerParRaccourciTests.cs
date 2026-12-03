using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Compte;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Étape D1b-207 : les raccourcis du bureau (<c>--jouer &lt;compte&gt;</c>). Lecture de l'argument, choix du compte gardé
    /// sur ce PC, compte inconnu, clé refusée, jeu déjà ouvert, et le canal vers un launcher déjà ouvert.
    /// </summary>
    public sealed class JouerParRaccourciTests
    {
        private const string Arg = "--jouer";

        // ─── Lecture de l'argument ─────────────────────────────────────────────────────────

        [Fact]
        public void L_argument_se_lit_sous_ses_deux_formes_et_vient_des_reglages()
        {
            Assert.Equal("--jouer", ReglagesDistribution.Embarques().ArgumentJouer);
            Assert.Equal("test", JouerParRaccourci.Lire(new[] { "--nouvelle-fenetre", "--jouer", " test " }, Arg, 64));
            Assert.Equal("test2", JouerParRaccourci.Lire(new[] { "--JOUER=test2" }, Arg, 64));
            Assert.Equal("autre", JouerParRaccourci.Lire(new[] { "--entrer", "autre" }, "--entrer", 64)); // nom du réglage
            Assert.Null(JouerParRaccourci.Lire(new[] { "--nouvelle-fenetre" }, Arg, 64));
            Assert.Null(JouerParRaccourci.Lire(new[] { "--jouer", "test" }, "", 64));
        }

        [Fact]
        public void Un_argument_sans_valeur_valable_donne_un_identifiant_vide()
        {
            Assert.Equal("", JouerParRaccourci.Lire(new[] { "--jouer" }, Arg, 64));
            Assert.Equal("", JouerParRaccourci.Lire(new[] { "--jouer", "--nouvelle-fenetre" }, Arg, 64));
            Assert.Equal("", JouerParRaccourci.Lire(new[] { "--jouer", new string('a', 65) }, Arg, 64));
            Assert.Equal("", JouerParRaccourci.Lire(new[] { "--jouer", "te\nst" }, Arg, 64));
        }

        // ─── Choix du compte ───────────────────────────────────────────────────────────────

        private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        [Fact]
        public void Le_compte_se_trouve_par_identifiant_puis_pseudo_puis_numero()
        {
            var comptes = new[]
            {
                new CompteMemorise(3, "Liora", "jeton-3", T0, "test"),
                new CompteMemorise(4, "test2", "jeton-4", T0),          // gardé avant D1b-207 : sans identifiant
                new CompteMemorise(5, "test", "jeton-5", T0, "autre"),  // pseudo = identifiant d'un autre : l'identifiant gagne
            };
            Assert.Equal(3, JouerParRaccourci.Trouver(comptes, "TEST")!.Id);
            Assert.Equal(4, JouerParRaccourci.Trouver(comptes, "test2")!.Id);
            Assert.Equal(5, JouerParRaccourci.Trouver(comptes, "5")!.Id);
            Assert.Null(JouerParRaccourci.Trouver(comptes, "inconnu"));
            Assert.Null(JouerParRaccourci.Trouver(comptes, ""));
            Assert.Null(JouerParRaccourci.Trouver(comptes, "-3"));
        }

        [Fact]
        public void L_identifiant_de_connexion_est_garde_avec_la_cle_et_jamais_en_clair()
        {
            var m = new PreferencesEnMemoire();
            var comptes = new ComptesMemorises(m);
            comptes.Garder(3, "Liora", "jeton-liora", "test");
            Assert.Equal("test", comptes.ParId(3)!.Login);
            string brut = m.Lire(ComptesMemorises.Cle);
            if (OperatingSystem.IsWindows()) Assert.DoesNotContain("test", brut);
        }

        // ─── Le contrôleur ─────────────────────────────────────────────────────────────────

        private static string Ok(long id, string login, string jeton)
            => JsonSerializer.Serialize(new
            {
                etat = "ok", jeton, memoriser = true,
                compte = new { id, login, pseudo = login, role = 1, deuxFa = false },
                gele = false, messageGel = "", emailManquant = false,
            });

        private sealed class Banc
        {
            public FauxTransport F { get; } = new FauxTransport().Repondre("etat", 200, "{\"version\":\"3.6.10.11\",\"comptes\":true}");
            public PreferencesEnMemoire M { get; } = new();
            public FauxDemarreur D { get; } = new();
            public ControleurLanceur C { get; }
            public int Lancements;

            public Banc()
            {
                var r = ReglagesLanceur.Actuels;
                var client = new ClientLanceur(F, r);
                var chercheur = new ChercheurClient(M, r, () => "");
                C = new ControleurLanceur(client, new SessionLanceur(M), chercheur,
                    () => { Lancements++; return new ChaineLancement().Ajouter(new EtapeJeu(D)); },
                    TextesLanceur.Actuels, r, a => a(), new ComptesMemorises(M, r), new FauxNavigateur(), () => null);
            }

            public ComptesMemorises Comptes => new(M);
        }

        private sealed class EtapeJeu : IEtapeLancement
        {
            private readonly FauxDemarreur _d;
            public EtapeJeu(FauxDemarreur d) => _d = d;
            public string Nom => "surveillance";
            public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
            {
                c.FinDuJeu = _d.Demarrer("Dofus.exe", "", "", new System.Collections.Generic.Dictionary<string, string>())!.Fin;
                return Task.FromResult(ResultatEtape.Suite());
            }
        }

        [Fact]
        public async Task Le_raccourci_entre_avec_la_cle_gardee_puis_lance_le_jeu()
        {
            var b = new Banc();
            b.Comptes.Garder(3, "test", "jeton-test", "test");
            b.Comptes.Garder(4, "test2", "jeton-test2", "test2");
            b.F.Repondre("reprendre", 200, Ok(4, "test2", "jeton-test2"))
               .Repondre("personnages", 200, "{\"personajes\":[{\"id\":77,\"nombre\":\"Orktuka\",\"nivel\":2,\"raza\":9}]}");

            await b.C.JouerAvecCompte("test2");

            var reprise = b.F.Demandes.Single(d => d.Route == "reprendre");
            Assert.Contains("jeton-test2", reprise.Corps);
            Assert.DoesNotContain(b.F.Demandes, d => d.Route == "connexion"); // jamais de mot de passe
            Assert.Equal(4, b.C.Compte!.Id);
            Assert.Equal(77, b.C.PersonnageChoisi);          // le premier (dernier joué), comme JOUER
            Assert.Equal(1, b.Lancements);
            Assert.Equal(1, b.D.Demarrages);
            Assert.True(b.C.EnJeu);

            // Le même compte une 2e fois : refusé avec la raison, rien ne repart.
            await b.C.JouerAvecCompte("test2");
            Assert.Equal(1, b.D.Demarrages);
            Assert.True(b.C.MessageEstErreur);
            Assert.Equal(TextesLanceur.Actuels.T("raccourci.dejaEnJeu", "test2"), b.C.Message);
            b.D.Fermer();
        }

        /// <summary>
        /// Le but de l'étape : le jeu de test tourne, le raccourci de test2 ouvre un 2e jeu à côté (comme fermer puis rouvrir
        /// le launcher le faisait le 24/11), avec la clé de test2 et sans toucher au jeu de test.
        /// </summary>
        [Fact]
        public async Task Le_raccourci_d_un_autre_compte_ouvre_un_2e_jeu_pendant_le_premier()
        {
            var b = new Banc();
            b.Comptes.Garder(3, "test", "jeton-test", "test");
            b.Comptes.Garder(4, "test2", "jeton-test2", "test2");
            b.F.Repondre("reprendre", 200, Ok(3, "test", "jeton-test"))
               .Repondre("reprendre", 200, Ok(4, "test2", "jeton-test2"))
               .Repondre("personnages", 200, "{\"personajes\":[]}");

            await b.C.JouerAvecCompte("test");
            Assert.True(b.C.EnJeu);
            Assert.Equal(1, b.D.Demarrages);

            // Le bouton JOUER garde sa règle : rien tant qu'un jeu tourne.
            await b.C.Jouer();
            Assert.Equal(1, b.D.Demarrages);

            await b.C.JouerAvecCompte("test2");
            Assert.Equal(2, b.D.Demarrages);
            Assert.Equal(2, b.Lancements);
            Assert.Equal(4, b.C.Compte!.Id);
            Assert.True(b.C.CompteEnJeu(3));
            Assert.True(b.C.CompteEnJeu(4));
            Assert.Equal(2, b.C.JeuxLances);
            var reprises = b.F.Demandes.Where(d => d.Route == "reprendre").Select(d => d.Corps).ToList();
            Assert.Contains("jeton-test2", reprises[1]);
            Assert.DoesNotContain(b.F.Demandes, d => d.Route == "connexion");

            // Les jeux se ferment : plus rien en jeu.
            b.D.Fermer();
            for (int i = 0; i < 200 && b.C.EnJeu; i++) await Task.Delay(25);
            Assert.False(b.C.EnJeu);
            Assert.False(b.C.CompteEnJeu(3));
        }

        [Fact]
        public async Task Un_compte_pas_garde_sur_ce_PC_ouvre_la_connexion_avec_un_message()
        {
            var b = new Banc();
            b.Comptes.Garder(3, "test", "jeton-test", "test");

            await b.C.JouerAvecCompte("test3");

            Assert.Equal(EcranId.Connexion, b.C.Ecran);
            Assert.True(b.C.MessageEstErreur);
            Assert.Equal(TextesLanceur.Actuels.T("raccourci.compteInconnu", "test3"), b.C.Message);
            Assert.DoesNotContain(b.F.Demandes, d => d.Route == "reprendre");
            Assert.Equal(0, b.Lancements);
            Assert.Null(b.C.Compte);
        }

        [Fact]
        public async Task Une_cle_expiree_ouvre_la_connexion_et_oublie_le_compte()
        {
            var b = new Banc();
            b.Comptes.Garder(3, "test", "jeton-test", "test");
            b.F.Repondre("reprendre", 401, "{\"code\":\"session\",\"message\":\"Reconnectez-vous.\"}");

            await b.C.JouerAvecCompte("test");

            Assert.Equal(EcranId.Connexion, b.C.Ecran);
            Assert.Null(b.C.Compte);
            Assert.Empty(b.C.ComptesSurCePc);
            Assert.Equal(0, b.Lancements);
            Assert.Equal(TextesLanceur.Actuels.T("raccourci.entreeRatee", "test", TextesLanceur.Actuels.T("motifs.session")), b.C.Message);
        }

        [Fact]
        public void Les_textes_du_raccourci_existent()
        {
            var t = TextesLanceur.Actuels;
            foreach (string cle in new[] { "raccourci.enCours", "raccourci.compteInconnu", "raccourci.entreeRatee", "raccourci.dejaEnJeu",
                                           "raccourci.occupe", "journal.raccourciRelaye", "journal.raccourciNonRelaye",
                                           "journal.raccourciAncienneFenetre", "journal.raccourciEcouteErreur" })
                Assert.True(t.A(cle), cle);
        }

        // ─── Le canal vers le launcher déjà ouvert ─────────────────────────────────────────

        [Fact]
        public async Task La_demande_passe_au_launcher_deja_ouvert()
        {
            string canal = "AstresangJouerTest-" + Guid.NewGuid().ToString("N");
            var recue = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (JouerParRaccourci.Ecouter(canal, 64, id => recue.TrySetResult(id)))
            {
                Assert.True(JouerParRaccourci.Relayer(canal, "test2", TimeSpan.FromSeconds(5)));
                Assert.Equal("test2", await recue.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            }
            // Personne n'écoute : faux, sans attendre plus que le délai.
            Assert.False(JouerParRaccourci.Relayer("AstresangJouerTest-" + Guid.NewGuid().ToString("N"), "test", TimeSpan.FromMilliseconds(200)));
        }
    }
}
