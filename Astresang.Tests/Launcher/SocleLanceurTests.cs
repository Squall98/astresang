using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Le socle du nouveau launcher (étape DL-02), sans fenêtre : textes par clé, réglages, recherche du jeu,
    /// lancement en étapes branchables, lecture des réponses du serveur, réseau hors du fil de l'interface.
    /// </summary>
    public sealed class SocleLanceurTests
    {
        [Fact]
        public void Le_libelle_du_journal_du_lanceur_est_dans_les_textes_francais()
        {
            var textes = TextesLanceur.Charger("fr");
            Assert.Equal("[Lanceur] Impossible de démarrer le serveur (incident).",
                textes.Journal("demarrageServeurErreur", "incident"));
        }

        [Fact]
        public void L_ancien_lanceur_explique_le_refus_du_serveur()
        {
            using var refus = System.Text.Json.JsonDocument.Parse(
                """{"bien":false,"motivo":"ancien-chemin"}""");

            Assert.Equal("Pour jouer, ferme cette fenêtre et ouvre le nouveau lanceur.",
                LauncherService.MotivoDe(refus.RootElement));
        }

        private static readonly TextesLanceur T = TextesLanceur.Charger("fr", Path.GetTempPath());
        private static readonly ReglagesLanceur R = ReglagesLanceur.Charger(Path.GetTempPath());

        // ─── Textes ─────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_textes_sont_rangés_par_écran()
        {
            var ecrans = T.Ecrans();
            foreach (string e in new[] { "fenetre", "nav", "barre", "accueil", "connexion", "code", "jouer", "options", "installation", "lancement", "motifs" })
            {
                Assert.Contains(e, ecrans);
                Assert.NotEmpty(T.ClesDe(e));
            }
            Assert.Equal("Se connecter", T.T("connexion.seConnecter"));
        }

        [Fact]
        public void Une_clé_absente_se_voit()
        {
            Assert.StartsWith(TextesLanceur.MarqueManquant, T.T("accueil.nexiste_pas"));
            Assert.False(T.A("accueil.nexiste_pas"));
        }

        [Fact]
        public void Chaque_motif_du_contrat_a_sa_phrase()
        {
            // Les motifs de docs\api-launcher.md, et ceux que le launcher pose lui-même.
            string[] motifs =
            {
                "identifiants", "session", "attente", "email-a-verifier", "verrouille", "vpn", "2fa-staff", "autre-pc",
                "defi", "demande", "code-site", "cuenta-ya-abierta", "tope-de-clientes", "code", "service", "file-attente",
                "banni", "banni-ip", "banni-pc", Contract.MotivoAncienChemin, ContratLanceur.MotifInjoignable, ContratLanceur.MotifReponse,
                EtapeClient.MotifIntrouvable, EtapeDemarrage.MotifDemarrage, "annule",
            };
            foreach (string m in motifs) Assert.True(T.A("motifs." + m), $"motifs.{m} manque dans textes.fr.json");
            Assert.Contains("(xyz)", T.Motif("xyz"));
            Assert.Contains("5 min", T.Motif("attente", 300));
            Assert.Contains("45 s", T.Motif("attente", 45));
        }

        [Fact]
        public void Chaque_étape_du_lancement_a_son_texte()
        {
            var chaine = EtapesParDefaut.Chaine(new ServicesLancement { Client = new ClientLanceur(new FauxTransport(), R), Chercheur = new ChercheurClient(new PreferencesEnMemoire(), R, () => "") });
            foreach (string nom in chaine.Noms) Assert.True(T.A("lancement.etape." + nom), nom);
        }

        [Fact]
        public void Un_fichier_à_côté_remplace_une_phrase_et_garde_les_autres()
        {
            string dossier = Directory.CreateTempSubdirectory("dl02-textes").FullName;
            File.WriteAllText(Path.Combine(dossier, "textes.fr.json"), "{ \"connexion\": { \"seConnecter\": \"Entrer\" } }");
            var t = TextesLanceur.Charger("fr", dossier);
            Assert.Equal("Entrer", t.T("connexion.seConnecter"));
            Assert.Equal(T.T("connexion.motDePasse"), t.T("connexion.motDePasse"));
        }

        [Fact]
        public void Aucun_texte_affiché_dans_le_code_du_nouveau_launcher()
        {
            // Les écrans ne prennent leurs phrases que par T("ecran.cle") : une chaîne avec une lettre accentuée
            // ou une phrase en clair hors commentaire serait un texte écrit en dur.
            string racine = RacineDeLaSolution();
            foreach (string dossier in new[] { "Ecrans", "Lancement", "Installation", "Reseau" })
            {
                foreach (string f in Directory.GetFiles(Path.Combine(racine, "Astresang.Launcher", dossier), "*.cs"))
                {
                    foreach (string ligne in File.ReadAllLines(f))
                    {
                        string l = ligne.Trim();
                        if (l.StartsWith("//") || l.StartsWith("///") || l.Contains("Console.WriteLine") || l.Contains("throw new")) continue;
                        foreach (var m in System.Text.RegularExpressions.Regex.Matches(l, "\"([^\"\\\\]|\\\\.)*\"").Cast<System.Text.RegularExpressions.Match>())
                        {
                            string s = m.Value.Trim('"');
                            bool phrase = s.Contains(' ') && System.Text.RegularExpressions.Regex.IsMatch(s, "[a-zà-ÿ]{3,} [a-zà-ÿ]{2,}", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                                          && !s.StartsWith("{") && !s.Contains("{0}") && !s.Contains("Auto,");
                            Assert.False(phrase, $"{Path.GetFileName(f)} : texte en dur ? {m.Value}");
                        }
                    }
                }
            }
        }

        // ─── Réglages ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_réglages_ont_leur_valeur_et_leur_repli()
        {
            Assert.Equal("nouvelle", R.FenetreParDefaut);   // D1b-165 : décision de la conversation principale du 23/11
            Assert.Equal(TimeSpan.FromSeconds(15), R.DelaiRequete);
            Assert.Equal("#FF3B1F", R.Couleur("rouge", "x"));
            var vide = new ReglagesLanceur(new JsonObject());
            Assert.Equal("Dofus.exe", vide.ExeDuJeu);
            Assert.Equal(TimeSpan.FromSeconds(2), vide.DelaiSonde);
            Assert.Equal("nouvelle", vide.FenetreParDefaut);
        }

        [Theory]
        [InlineData(new string[0], "ancienne", false)]
        [InlineData(new string[0], "nouvelle", true)]
        [InlineData(new[] { "--nouvelle-fenetre" }, "ancienne", true)]
        [InlineData(new[] { "--ancienne-fenetre" }, "nouvelle", false)]
        public void La_fenêtre_ouverte_suit_l_argument_puis_le_réglage(string[] args, string parDefaut, bool nouvelle)
            => Assert.Equal(nouvelle, Astresang.Launcher.Program.ChoixDeFenetre(args, parDefaut));

        // ─── Recherche du jeu (Installation/) ───────────────────────────────────────────────

        [Fact]
        public void Le_jeu_choisi_passe_avant_celui_d_à_côté()
        {
            using var choisi = new FauxJeu();
            using var aCote = new FauxJeu();
            var m = new PreferencesEnMemoire();
            var ch = new ChercheurClient(m, R, () => aCote.Dossier);
            var r = ch.Chercher();
            Assert.Equal(aCote.Exe, r.Chemin);
            Assert.Equal(SourceClient.ACote, r.Source);

            Assert.True(ch.Choisir(choisi.Exe));
            r = ch.Chercher();
            Assert.Equal(choisi.Exe, r.Chemin);
            Assert.Equal(SourceClient.Choix, r.Source);
        }

        [Fact]
        public void Un_exe_sans_son_dossier_de_données_n_est_pas_le_jeu()
        {
            using var faux = new FauxJeu(avecDonnees: false);
            var ch = new ChercheurClient(new PreferencesEnMemoire(), R, () => faux.Dossier);
            Assert.False(ch.EstLeJeu(faux.Exe));
            Assert.False(ch.Choisir(faux.Exe));
            var r = ch.Chercher();
            Assert.False(r.Trouve);
            Assert.Contains(r.Essais, e => e.Chemin == faux.Exe && !e.Valide);
            Assert.False(ch.EstLeJeu(Path.Combine(faux.Dossier, "Autre.exe")));
        }

        [Fact]
        public void Un_choix_qui_a_disparu_laisse_chercher_ailleurs()
        {
            using var aCote = new FauxJeu();
            var m = new PreferencesEnMemoire();
            m.Ecrire(ChercheurClient.CleChoix, @"Z:\nulle-part\Dofus.exe");
            var r = new ChercheurClient(m, R, () => aCote.Dossier).Chercher();
            Assert.Equal(aCote.Exe, r.Chemin);
            Assert.Equal(2, r.Essais.Count(e => e.Source != SourceClient.Reglage));
        }

        [Fact]
        public void Les_dossiers_du_réglage_sont_regardés_en_dernier()
        {
            using var jeu = new FauxJeu();
            var reglages = new ReglagesLanceur(JsonNode.Parse("{\"installation\":{\"dossiers\":[\"" + jeu.Dossier.Replace("\\", "\\\\") + "\"]}}")!.AsObject());
            var r = new ChercheurClient(new PreferencesEnMemoire(), reglages, () => "").Chercher();
            Assert.Equal(SourceClient.Reglage, r.Source);
            Assert.Equal(jeu.Exe, r.Chemin);
        }

        // ─── Lecture des réponses ───────────────────────────────────────────────────────────

        [Fact]
        public void Une_réponse_se_lit_par_son_motif_jamais_par_sa_phrase()
        {
            Assert.True(ReponseLanceur.Lire(true, 200, "{\"etat\":\"ok\"}").Ok);
            var refus = ReponseLanceur.Lire(true, 401, "{\"code\":\"identifiants\",\"message\":\"Phrase du serveur\"}");
            Assert.False(refus.Ok);
            Assert.Equal("identifiants", refus.Motif);
            var attente = ReponseLanceur.Lire(true, 429, "{\"code\":\"attente\",\"message\":\"x\",\"attenteSecondes\":300}");
            Assert.Equal(300, attente.AttenteSecondes);
            Assert.Equal(ContratLanceur.MotifInjoignable, ReponseLanceur.Lire(false, 0, "").Motif);
            Assert.Equal(ContratLanceur.MotifReponse, ReponseLanceur.Lire(true, 200, "{pas du json").Motif);
            Assert.Equal("http-500", ReponseLanceur.Lire(true, 500, "{}").Motif);
        }

        [Fact]
        public async Task Les_routes_et_les_corps_suivent_le_contrat()
        {
            var f = new FauxTransport().Repondre("ticket", 200, "{}");
            var c = new ClientLanceur(f, R);
            await c.Ticket("jet", "pc", "fr");
            await c.Connexion("lina", "mdp", "pc", "Windows");
            Assert.True(f.Demandes.TryDequeue(out var d1));
            Assert.Equal(ContratLanceur.RouteTicket, d1.Route);
            Assert.Contains("\"jeton\":\"jet\"", d1.Corps);
            Assert.Contains("\"appareil\":\"pc\"", d1.Corps);
            Assert.Contains("\"idioma\":\"fr\"", d1.Corps);
            Assert.True(f.Demandes.TryDequeue(out var d2));
            Assert.Equal(ContratLanceur.RouteConnexion, d2.Route);
            Assert.Contains("\"identifiant\":\"lina\"", d2.Corps);
        }

        [Fact]
        public async Task Un_transport_qui_bloque_ne_bloque_pas_l_appelant()
        {
            // Le client rend la main tout de suite, même si le fil vers le serveur reste bloqué : rien ne gèle.
            var bloque = new TransportBloque();
            var c = new ClientLanceur(bloque, R);
            var debut = DateTime.UtcNow;
            var tache = c.Etat();
            Assert.True(DateTime.UtcNow - debut < TimeSpan.FromSeconds(1));
            Assert.False(tache.IsCompleted);
            bloque.Liberer();
            Assert.True((await tache).Ok);
        }

        private sealed class TransportBloque : ITransportLanceur
        {
            private readonly ManualResetEventSlim _porte = new(false);
            public void Liberer() => _porte.Set();
            public Task<(bool Arrivee, int Http, string Json)> Envoyer(System.Net.Http.HttpMethod m, string route, string corps, TimeSpan delai, CancellationToken a)
            {
                _porte.Wait(TimeSpan.FromSeconds(10)); // bloque le fil appelant, exprès
                return Task.FromResult((true, 200, "{}"));
            }
        }

        // ─── Lancement en étapes ────────────────────────────────────────────────────────────

        private static (ServicesLancement S, FauxTransport F, FauxDemarreur D, FauxJeu J) Services()
        {
            var jeu = new FauxJeu();
            var f = new FauxTransport()
                .Repondre("etat", 200, "{\"version\":\"3.6.10.10\"}")
                .Repondre("ticket", 200, "{\"instancia\":7,\"hash\":\"" + new string('a', 64) + "\",\"expireDans\":60,\"compte\":3,\"role\":1,\"idioma\":\"fr\",\"gele\":false,\"messageGel\":\"\"}")
                .Repondre("fin", 200, "{\"bien\":true}");
            var d = new FauxDemarreur();
            var s = new ServicesLancement
            {
                Client = new ClientLanceur(f, R),
                Chercheur = new ChercheurClient(new PreferencesEnMemoire(), R, () => jeu.Dossier),
                Demarreur = d,
                Ecran = () => (1600, 900),
                DrapeauxPacks = _ => "",
                EmpreintesTls = () => new[] { "empreinte-1" },
            };
            return (s, f, d, jeu);
        }

        [Fact]
        public async Task Le_lancement_joue_les_six_étapes_dans_l_ordre()
        {
            var (s, f, d, jeu) = Services();
            using var _ = jeu;
            var chaine = EtapesParDefaut.Chaine(s);
            Assert.Equal(new[] { "serveur", "client", "ticket", "arguments", "demarrage", "surveillance" }, chaine.Noms);

            var vues = new System.Collections.Generic.List<string>();
            chaine.Progres += (nom, _, _) => vues.Add(nom);
            var c = new ContexteLancement { Jeton = "jet", Appareil = "pc", Idioma = "fr" };
            var r = await chaine.Lancer(c);

            Assert.True(r.Ok, r.Motif);
            Assert.Equal(chaine.Noms, vues);
            Assert.Equal(jeu.Exe, d.Exe);
            Assert.Contains("--hash " + new string('a', 64), d.Arguments);
            Assert.Contains("--instanceId 7", d.Arguments);
            Assert.Contains("-screen-width 1600", d.Arguments);
            Assert.Equal(new string('a', 64), d.Environnement["ZAAP_HASH"]);
            Assert.Equal("empreinte-1", d.Environnement["ASTRESANG_TLS_PIN"]);
            Assert.Equal("1", d.Environnement["ASTRESANG_ACCOUNT_ROLE"]);
            Assert.Equal(0, f.Nombre("fin"));

            d.Fermer();
            await c.FinDuJeu.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, f.Nombre("fin"));
        }

        [Fact]
        public async Task Une_étape_se_branche_par_son_nom()
        {
            var (s, _, d, jeu) = Services();
            using var _j = jeu;
            var chaine = EtapesParDefaut.Chaine(s)
                .InsererAvant(EtapesParDefaut.Demarrage, new EtapeDeTest("controle", ResultatEtape.Suite()))
                .InsererApres(EtapesParDefaut.Serveur, new EtapeDeTest("maj", ResultatEtape.Suite()));
            Assert.Equal(new[] { "serveur", "maj", "client", "ticket", "arguments", "controle", "demarrage", "surveillance" }, chaine.Noms);
            Assert.True((await chaine.Lancer(new ContexteLancement())).Ok);
            Assert.Throws<ArgumentException>(() => chaine.Ajouter(new EtapeDeTest("maj", ResultatEtape.Suite())));
            Assert.Throws<ArgumentException>(() => chaine.InsererAvant("nexiste-pas", new EtapeDeTest("x", ResultatEtape.Suite())));
            Assert.True(chaine.Retirer("maj"));
            Assert.Equal(1, d.Demarrages);
        }

        [Fact]
        public async Task Un_refus_après_le_ticket_rend_le_compte_tout_de_suite()
        {
            var (s, f, d, jeu) = Services();
            using var _ = jeu;
            var chaine = EtapesParDefaut.Chaine(s).InsererAvant(EtapesParDefaut.Demarrage, new EtapeDeTest("controle", ResultatEtape.Refus("mod-inconnu")));
            var r = await chaine.Lancer(new ContexteLancement { Jeton = "jet", Appareil = "pc" });
            Assert.False(r.Ok);
            Assert.Equal("controle", r.EtapeEchouee);
            Assert.Equal("mod-inconnu", r.Motif);
            Assert.Equal(0, d.Demarrages);
            Assert.Equal(1, f.Nombre("fin")); // le ticket s'est défait
        }

        [Fact]
        public async Task Serveur_muet_jeu_introuvable_jeu_qui_ne_démarre_pas()
        {
            var (s, f, d, jeu) = Services();
            using var _ = jeu;

            var muet = new ServicesLancement { Client = new ClientLanceur(new FauxTransport(), R), Chercheur = s.Chercheur, Demarreur = d };
            var r = await EtapesParDefaut.Chaine(muet).Lancer(new ContexteLancement());
            Assert.Equal(("serveur", ContratLanceur.MotifInjoignable), (r.EtapeEchouee, r.Motif));

            var sansJeu = new ServicesLancement { Client = s.Client, Chercheur = new ChercheurClient(new PreferencesEnMemoire(), R, () => ""), Demarreur = d };
            r = await EtapesParDefaut.Chaine(sansJeu).Lancer(new ContexteLancement());
            Assert.Equal(("client", EtapeClient.MotifIntrouvable), (r.EtapeEchouee, r.Motif));
            Assert.Equal(0, f.Nombre("ticket")); // pas de ticket demandé sans jeu

            d.Refuser = true;
            r = await EtapesParDefaut.Chaine(s).Lancer(new ContexteLancement());
            Assert.Equal(("demarrage", EtapeDemarrage.MotifDemarrage), (r.EtapeEchouee, r.Motif));
            Assert.Equal(1, f.Nombre("fin"));
        }

        [Fact]
        public async Task Un_ticket_refusé_donne_le_motif_du_serveur()
        {
            var (s, _, d, jeu) = Services();
            using var _j = jeu;
            var f = new FauxTransport().Repondre("etat", 200, "{}").Repondre("ticket", 409, "{\"code\":\"cuenta-ya-abierta\",\"message\":\"x\"}");
            var s2 = new ServicesLancement { Client = new ClientLanceur(f, R), Chercheur = s.Chercheur, Demarreur = d };
            var r = await EtapesParDefaut.Chaine(s2).Lancer(new ContexteLancement());
            Assert.Equal(("ticket", "cuenta-ya-abierta"), (r.EtapeEchouee, r.Motif));
            Assert.Equal("Ce compte est déjà en jeu.", T.Motif(r.Motif));
        }

        [Fact]
        public async Task Une_étape_qui_plante_arrête_proprement()
        {
            var chaine = new ChaineLancement().Ajouter(new EtapeQuiPlante());
            var r = await chaine.Lancer(new ContexteLancement());
            Assert.False(r.Ok);
            Assert.Equal("plante", r.Motif);
        }

        private sealed class EtapeDeTest : IEtapeLancement
        {
            private readonly ResultatEtape _r;
            public EtapeDeTest(string nom, ResultatEtape r) { Nom = nom; _r = r; }
            public string Nom { get; }
            public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken a) => Task.FromResult(_r);
        }

        private sealed class EtapeQuiPlante : IEtapeLancement
        {
            public string Nom => "plante";
            public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken a) => throw new InvalidOperationException("boum");
        }

        // ─── Session ────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_jeton_est_gardé_chiffré_et_l_appareil_tiré_une_fois()
        {
            var m = new PreferencesEnMemoire();
            var s = new SessionLanceur(m);
            string a = s.Appareil;
            Assert.True(a.Length >= 40);
            Assert.Equal(a, new SessionLanceur(m).Appareil);
            Assert.NotEqual(a, new SessionLanceur(new PreferencesEnMemoire()).Appareil);

            s.Memoriser("jeton-secret-123");
            Assert.DoesNotContain("jeton-secret-123", m.Lire(SessionLanceur.CleJeton));
            Assert.Equal("jeton-secret-123", s.JetonMemorise);
            s.Oublier();
            Assert.Equal("", s.JetonMemorise);
        }

        internal static string RacineDeLaSolution()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? AppContext.BaseDirectory;
        }
    }
}
