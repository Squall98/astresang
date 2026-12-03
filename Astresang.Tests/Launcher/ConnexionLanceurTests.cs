using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Network;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Security;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Compte;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>Un navigateur de théâtre : il note les adresses ouvertes, et fait ce qu'on lui dit (le site, le joueur…).</summary>
    public sealed class FauxNavigateur : INavigateur
    {
        public ConcurrentQueue<string> Ouvertes { get; } = new();
        public Func<string, bool>? Quand { get; set; }

        public bool Ouvrir(string adresse)
        {
            Ouvertes.Enqueue(adresse);
            return Quand?.Invoke(adresse) ?? true;
        }
    }

    /// <summary>
    /// La connexion du launcher côté launcher (étape DL-10), contre un faux serveur : renvoi au site après 3 échecs,
    /// comptes mémorisés liés au PC, compte oublié quand le serveur refuse son jeton (mot de passe changé), certificat
    /// refusé dit tel quel, adresse et empreinte du serveur, ports en plus du relais (second monde).
    /// Le parcours de bout en bout contre le vrai serveur : <c>Comptes\LanceurDeBoutEnBoutTests</c>.
    /// </summary>
    [Collection("Liens du launcher")] // D1b-224 : LiensAppris est partagé
    public sealed class ConnexionLanceurTests
    {
        private static string Ok(long id, string pseudo, string jeton, bool memoriser = true)
            => JsonSerializer.Serialize(new
            {
                etat = "ok", jeton, memoriser,
                compte = new { id, pseudo, role = 1, deuxFa = false },
                gele = false, messageGel = "", emailManquant = false,
            });

        private const string Refus = "{\"code\":\"identifiants\",\"message\":\"Identifiant ou mot de passe incorrect.\"}";
        private const string Session = "{\"code\":\"session\",\"message\":\"Reconnectez-vous.\"}";

        private sealed class Banc
        {
            public FauxTransport F { get; } = new FauxTransport().Repondre("etat", 200, "{\"version\":\"3.6.10.10\",\"comptes\":true}");
            public PreferencesEnMemoire M { get; } = new();
            public FauxNavigateur N { get; } = new();
            public RefusCertificat? Refus { get; set; }
            public ControleurLanceur C { get; }
            public ReglagesLanceur R { get; }

            public Banc(string? reglagesEnPlus = null, Func<ChaineLancement>? chaine = null)
            {
                R = reglagesEnPlus == null ? ReglagesLanceur.Actuels : AvecReglages(reglagesEnPlus);
                var client = new ClientLanceur(F, R);
                var chercheur = new ChercheurClient(M, R, () => "");
                var services = new ServicesLancement { Client = client, Chercheur = chercheur, Demarreur = new FauxDemarreur(), Ecran = () => (1600, 900), DrapeauxPacks = _ => "", EmpreintesTls = () => Array.Empty<string>() };
                C = new ControleurLanceur(client, new SessionLanceur(M), chercheur, chaine ?? (() => EtapesParDefaut.Chaine(services)),
                    TextesLanceur.Actuels, R, a => a(), new ComptesMemorises(M, R), N, () => Refus);
            }

            public ComptesMemorises Comptes => new(M, R);
        }

        private static ReglagesLanceur AvecReglages(string json)
        {
            var dessous = FichierJson.Embarque(ReglagesLanceur.Fichier);
            FichierJson.Fusionner(dessous, (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!);
            return new ReglagesLanceur(dessous);
        }

        // ─── Renvoi au site après 3 échecs ─────────────────────────────────────────────────

        [Fact]
        public async Task Trois_mots_de_passe_refuses_renvoient_au_site()
        {
            var b = new Banc("{\"liens\":{\"site\":\"https://site.example\"}}");
            b.F.Repondre("connexion", 401, Refus);

            await b.C.SeConnecter("lina", "faux 1", true);
            await b.C.SeConnecter("lina", "faux 2", true);
            Assert.False(b.C.RenvoiSite);
            Assert.Equal(TextesLanceur.Actuels.T("motifs.identifiants"), b.C.Message);

            await b.C.SeConnecter("lina", "faux 3", true);
            Assert.Equal(3, b.C.EchecsConnexion);
            Assert.True(b.C.RenvoiSite);
            Assert.True(b.C.SiteConnu);
            Assert.Equal(TextesLanceur.Actuels.T("connexion.renvoiSite", 3), b.C.Message);

            // « Mot de passe oublié ? » : la page du site (réglage), dans le navigateur du joueur.
            Assert.True(b.C.OuvrirAideDuSite());
            Assert.Equal("https://site.example/compte/mot-de-passe-oublie", Assert.Single(b.N.Ouvertes));
        }

        [Fact]
        public async Task Sans_site_connu_le_renvoi_propose_seulement_la_connexion_par_le_site()
        {
            var b = new Banc("{\"liens\":{\"site\":\"\",\"site_local\":\"\"},\"connexion\":{\"echecs_avant_site\":1}}");
            b.F.Repondre("connexion", 401, Refus);
            await b.C.SeConnecter("lina", "faux", true);
            Assert.True(b.C.RenvoiSite);
            Assert.False(b.C.SiteConnu);
            Assert.False(b.C.OuvrirAideDuSite());
            Assert.Empty(b.N.Ouvertes);
        }

        [Fact]
        public async Task Une_connexion_reussie_remet_le_compte_des_echecs_a_zero()
        {
            var b = new Banc();
            b.F.Repondre("connexion", 401, Refus).Repondre("connexion", 401, Refus).Repondre("connexion", 200, Ok(3, "Liora", "jeton-1"));
            await b.C.SeConnecter("lina", "faux", true);
            await b.C.SeConnecter("lina", "faux", true);
            await b.C.SeConnecter("lina", "bon", true);
            Assert.Equal(0, b.C.EchecsConnexion);
            Assert.False(b.C.RenvoiSite);
            Assert.Equal(EcranId.Jouer, b.C.Ecran);
        }

        // ─── Comptes mémorisés ─────────────────────────────────────────────────────────────

        [Fact]
        public async Task Comptes_memorises_un_clic_pour_entrer_et_oublier()
        {
            var b = new Banc();
            b.F.Repondre("connexion", 200, Ok(4, "Brindille", "jeton-brindille")).Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b.C.SeConnecter("brindille", "mdp", true);
            await b.C.SeConnecter("liora", "mdp", true);
            Assert.Equal(new[] { "Liora", "Brindille" }, b.C.ComptesSurCePc.Select(c => c.Pseudo));

            // Un clic sur Brindille : reprendre avec SON jeton, sans mot de passe.
            b.F.Repondre("reprendre", 200, Ok(4, "Brindille", "jeton-brindille"));
            await b.C.EntrerAvec(4);
            var demande = b.F.Demandes.Last(d => d.Route == "reprendre");
            Assert.Contains("jeton-brindille", demande.Corps);
            Assert.Equal("Brindille", b.C.Compte!.Pseudo);
            Assert.Equal(EcranId.Jouer, b.C.Ecran);
            Assert.Equal("Brindille", b.C.ComptesSurCePc[0].Pseudo); // le dernier utilisé en tête

            // « Oublier » : retiré de ce PC, et le serveur oublie le jeton.
            await b.C.OublierCompte(3);
            Assert.Equal(new[] { "Brindille" }, b.C.ComptesSurCePc.Select(c => c.Pseudo));
            Assert.Contains(b.F.Demandes, d => d.Route == "deconnexion" && d.Corps.Contains("jeton-liora"));

            // « Se déconnecter » retire aussi le compte en cours de la liste (contrat).
            await b.C.SeDeconnecter();
            Assert.Empty(b.C.ComptesSurCePc);
        }

        [Fact]
        public async Task Le_staff_et_rester_decoche_ne_sont_jamais_memorises()
        {
            var b = new Banc();
            b.F.Repondre("connexion", 200, Ok(9, "Modo", "jeton-staff", memoriser: false));
            await b.C.SeConnecter("modo", "mdp", true);
            Assert.Empty(b.C.ComptesSurCePc);
            Assert.Equal("", b.M.Lire(ComptesMemorises.Cle));

            b.F.Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b.C.SeConnecter("liora", "mdp", rester: false);
            Assert.Empty(b.C.ComptesSurCePc);
        }

        [Fact]
        public void Les_comptes_sont_chiffres_par_Windows_et_limites()
        {
            var m = new PreferencesEnMemoire();
            var r = AvecReglages("{\"comptes\":{\"max_memorises\":2}}");
            var heure = DateTimeOffset.UtcNow;
            var comptes = new ComptesMemorises(m, r, () => heure = heure.AddSeconds(1));
            comptes.Garder(1, "Un", "jeton-un-secret");
            comptes.Garder(2, "Deux", "jeton-deux-secret");
            comptes.Garder(3, "Trois", "jeton-trois-secret");
            Assert.Equal(new[] { "Trois", "Deux" }, comptes.Liste.Select(c => c.Pseudo)); // le plus ancien est parti
            string brut = m.Lire(ComptesMemorises.Cle);
            Assert.DoesNotContain("jeton-", brut);
            Assert.DoesNotContain("Trois", brut);
            if (OperatingSystem.IsWindows()) Assert.StartsWith("dpapi:", brut);

            // Le même compte reconnecté : son jeton est remplacé, pas doublé.
            comptes.Garder(2, "Deux", "jeton-deux-nouveau");
            Assert.Equal(2, comptes.Liste.Count);
            Assert.Equal("jeton-deux-nouveau", comptes.ParId(2)!.Jeton);
        }

        // ─── Mot de passe changé : le jeton ne vaut plus ───────────────────────────────────

        [Fact]
        public async Task Jeton_refuse_au_clic_le_compte_est_oublie_et_la_connexion_revient()
        {
            var b = new Banc();
            b.F.Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b.C.SeConnecter("liora", "mdp", true);
            await b.C.SeDeconnecter();
            b.Comptes.Garder(3, "Liora", "jeton-liora"); // gardé d'une autre fois

            b.F.Repondre("reprendre", 401, Session);
            await b.C.EntrerAvec(3);
            Assert.Null(b.C.Compte);
            Assert.Empty(b.C.ComptesSurCePc);
            Assert.Equal(EcranId.Connexion, b.C.Ecran);
            Assert.Equal(TextesLanceur.Actuels.T("motifs.session"), b.C.Message);
        }

        [Fact]
        public async Task Jouer_refuse_pour_session_oublie_le_compte()
        {
            var b = new Banc();
            b.F.Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b.C.SeConnecter("liora", "mdp", true);
            Assert.Single(b.C.ComptesSurCePc);

            // Le mot de passe a été changé sur le site : le ticket est refusé.
            var chaine = new ChaineLancement().Ajouter(new EtapeQuiRefuse("session"));
            var b2 = new Banc(chaine: () => chaine);
            b2.F.Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b2.C.SeConnecter("liora", "mdp", true);
            await b2.C.Jouer();
            Assert.Null(b2.C.Compte);
            Assert.Empty(b2.C.ComptesSurCePc);
            Assert.Equal(EcranId.Connexion, b2.C.Ecran);
            Assert.Equal("", b2.M.Lire(SessionLanceur.CleJeton));
        }

        private sealed class EtapeQuiRefuse : IEtapeLancement
        {
            private readonly string _motif;
            public EtapeQuiRefuse(string motif) => _motif = motif;
            public string Nom => "ticket";
            public Task<ResultatEtape> Executer(ContexteLancement c, System.Threading.CancellationToken annuler) => Task.FromResult(ResultatEtape.Refus(_motif));
        }

        [Fact]
        public async Task Le_jeu_ferme_le_launcher_verifie_la_connexion_et_oublie_un_jeton_revoque()
        {
            var demarreur = new FauxDemarreur();
            var chaine = new ChaineLancement().Ajouter(new EtapeJeuDeTheatre(demarreur));
            var b = new Banc(chaine: () => chaine);
            b.F.Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b.C.SeConnecter("liora", "mdp", true);
            await b.C.Jouer();
            Assert.True(b.C.EnJeu);

            // Le serveur sort le jeu (mot de passe changé, A7) et révoque le jeton.
            b.F.Repondre("reprendre", 401, Session);
            demarreur.Fermer();
            await Attendre(() => b.C.Compte == null);
            Assert.False(b.C.EnJeu);
            Assert.Empty(b.C.ComptesSurCePc);
            Assert.Equal(EcranId.Connexion, b.C.Ecran);
            Assert.Equal(TextesLanceur.Actuels.T("motifs.session"), b.C.Message);
        }

        /// <summary>
        /// Étape D1b-202 (vérifications finales) : un personnage créé en jeu n'apparaissait pas dans « Mes personnages »
        /// (« Aucun personnage » restait affiché) tant que le launcher ne se reconnectait pas. À la fermeture du jeu,
        /// la liste est relue.
        /// </summary>
        [Fact]
        public async Task Le_jeu_ferme_le_launcher_relit_la_liste_des_personnages()
        {
            var demarreur = new FauxDemarreur();
            var chaine = new ChaineLancement().Ajouter(new EtapeJeuDeTheatre(demarreur));
            var b = new Banc(chaine: () => chaine);
            // Pas encore de personnage (une réponse seule resterait servie à chaque appel par le faux transport).
            b.F.Repondre("connexion", 200, Ok(3, "Liora", "jeton-liora"));
            await b.C.SeConnecter("liora", "mdp", true);
            await Attendre(() => b.C.PersonnagesCharges);
            Assert.Empty(b.C.Personnages);
            await b.C.Jouer();

            // Le personnage est créé dans le jeu, puis le jeu se ferme.
            b.F.Repondre("reprendre", 200, Ok(3, "Liora", "jeton-liora"))
               .Repondre("personnages", 200, "{\"personajes\":[{\"id\":13825563,\"nombre\":\"Orktuka\",\"nivel\":2,\"raza\":9}]}");
            demarreur.Fermer();
            await Attendre(() => b.C.Personnages.Count == 1);
            Assert.Equal("Orktuka", b.C.Personnages[0].Nom);
            Assert.NotNull(b.C.Compte);
        }

        private sealed class EtapeJeuDeTheatre : IEtapeLancement
        {
            private readonly FauxDemarreur _d;
            public EtapeJeuDeTheatre(FauxDemarreur d) => _d = d;
            public string Nom => "surveillance";
            public Task<ResultatEtape> Executer(ContexteLancement c, System.Threading.CancellationToken annuler)
            {
                var p = _d.Demarrer("Dofus.exe", "", "", new System.Collections.Generic.Dictionary<string, string>())!;
                c.FinDuJeu = p.Fin;
                return Task.FromResult(ResultatEtape.Suite());
            }
        }

        private static async Task Attendre(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
            Assert.True(condition(), "la condition n'est pas arrivée à temps");
        }

        // ─── « Se connecter avec le site » ─────────────────────────────────────────────────

        [Fact]
        public async Task Par_le_site_seul_le_retour_avec_le_bon_etat_compte_puis_echange_PKCE()
        {
            var b = new Banc();
            b.F.Repondre("site/demande", 200, "{\"demande\":\"d-1\",\"adresse\":\"https://site.example/compte/launcher?demande=d-1\",\"expireDans\":600}")
               .Repondre("site/echanger", 200, Ok(5, "Sora", "jeton-sora"));
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            int statutFaux = 0, statutBon = 0;
            Task? navigateur = null;
            b.N.Quand = adresse =>
            {
                var demande = JsonDocument.Parse(b.F.Demandes.Last(d => d.Route == "site/demande").Corps).RootElement;
                int port = demande.GetProperty("port").GetInt32();
                string etat = demande.GetProperty("etat").GetString()!;
                navigateur = Task.Run(async () =>
                {
                    // Une autre page du navigateur tente de glisser son code : refusée, le launcher attend toujours.
                    using (var r = await http.GetAsync($"http://127.0.0.1:{port}/astresang?code=code-pirate&etat=autre-etat")) statutFaux = (int)r.StatusCode;
                    using (var r = await http.GetAsync($"http://127.0.0.1:{port}/astresang?code=code-du-site&etat={etat}")) statutBon = (int)r.StatusCode;
                });
                return true;
            };

            await b.C.SeConnecterAvecLeSite();
            // Le launcher rend la main dès qu'il a le code : le navigateur, lui, lit encore sa réponse (D1b-130).
            Assert.NotNull(navigateur);
            await navigateur!.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(400, statutFaux);
            Assert.Equal(200, statutBon);
            Assert.Equal("Sora", b.C.Compte!.Pseudo);
            Assert.Equal(new[] { "Sora" }, b.C.ComptesSurCePc.Select(c => c.Pseudo));

            // La demande : 127.0.0.1, port en nombre, etat sûr, défi = SHA-256 du vérificateur envoyé à l'échange seulement.
            var dem = JsonDocument.Parse(b.F.Demandes.Single(d => d.Route == "site/demande").Corps).RootElement;
            var ech = JsonDocument.Parse(b.F.Demandes.Single(d => d.Route == "site/echanger").Corps).RootElement;
            Assert.Equal(JsonValueKind.Number, dem.GetProperty("port").ValueKind);
            Assert.Matches("^[A-Za-z0-9_-]{16,128}$", dem.GetProperty("etat").GetString());
            string verificateur = ech.GetProperty("verificateur").GetString()!;
            Assert.InRange(verificateur.Length, 43, 128);
            Assert.DoesNotContain(verificateur, b.F.Demandes.Single(d => d.Route == "site/demande").Corps);
            string defi = ConnexionParLeSite.Base64Url(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verificateur)));
            Assert.Equal(defi, dem.GetProperty("defi").GetString());
            Assert.Equal("code-du-site", ech.GetProperty("code").GetString());
            Assert.Equal(dem.GetProperty("appareil").GetString(), ech.GetProperty("appareil").GetString());
            Assert.Equal("https://site.example/compte/launcher?demande=d-1", Assert.Single(b.N.Ouvertes));
            // Se connecter ne prend pas de place dans la file : aucun ticket demandé (DP-46).
            Assert.Equal(0, b.F.Nombre("ticket"));
        }

        [Fact]
        public async Task Par_le_site_annuler_ferme_l_ecoute_et_un_navigateur_absent_est_dit()
        {
            var b = new Banc();
            b.F.Repondre("site/demande", 200, "{\"demande\":\"d-2\",\"adresse\":\"https://site.example/compte/launcher?demande=d-2\",\"expireDans\":600}");
            var parcours = b.C.SeConnecterAvecLeSite();
            await Attendre(() => b.C.Message == TextesLanceur.Actuels.T("site.attente"));
            Assert.True(b.C.AttenteSite);
            b.C.AnnulerSite();
            await parcours;
            Assert.Null(b.C.Compte);
            Assert.False(b.C.AttenteSite);
            Assert.False(b.C.Occupe);
            Assert.Equal(TextesLanceur.Actuels.T("motifs.site-annule"), b.C.Message);
            Assert.Equal(0, b.F.Nombre("site/echanger"));

            b.N.Quand = _ => false;
            await b.C.SeConnecterAvecLeSite();
            Assert.Equal(TextesLanceur.Actuels.T("motifs.navigateur"), b.C.Message);

            // Une adresse qui n'est pas une page web (un programme du PC) n'est jamais ouverte.
            var b3 = new Banc();
            b3.F.Repondre("site/demande", 200, "{\"demande\":\"d-3\",\"adresse\":\"file:///C:/Windows/System32/calc.exe\",\"expireDans\":600}");
            await b3.C.SeConnecterAvecLeSite();
            Assert.Empty(b3.N.Ouvertes);
            Assert.Null(b3.C.Compte);
            Assert.Equal(TextesLanceur.Actuels.T("motifs.reponse"), b3.C.Message);
        }

        // ─── Certificat refusé, adresse et empreinte ───────────────────────────────────────

        [Fact]
        public async Task Certificat_refuse_dit_un_vrai_message_pas_hors_ligne()
        {
            var b = new Banc();
            b.F.Silence("etat");                        // file : en ligne, puis silence
            await b.C.SonderServeur();
            Assert.True(b.C.ServeurEnLigne);
            Assert.False(b.C.CertificatRefuse);

            await b.C.SonderServeur();                  // serveur muet, sans refus : « Hors ligne », comme avant
            Assert.False(b.C.ServeurEnLigne);
            Assert.False(b.C.CertificatRefuse);

            b.Refus = new RefusCertificat(DateTimeOffset.UtcNow, "serveur.example", "haapi/1");
            b.F.Repondre("etat", 200, "{\"version\":\"3.6.10.10\"}");
            await b.C.SonderServeur();                  // le relais a refusé la clé : on le dit
            Assert.False(b.C.ServeurEnLigne);
            Assert.True(b.C.CertificatRefuse);
            Assert.Equal("serveur.example", b.C.HoteRefuse);
            Assert.NotEqual(TextesLanceur.Actuels.T("barre.horsLigne"), TextesLanceur.Actuels.T("barre.certificatRefuse"));
            Assert.Contains("serveur.example", TextesLanceur.Actuels.T("options.certificatRefuse", b.C.HoteRefuse));

            // L'empreinte corrigée, le relais repasse : le refus disparaît avec la première réponse.
            b.Refus = null;
            await b.C.SonderServeur();
            Assert.True(b.C.ServeurEnLigne);
            Assert.False(b.C.CertificatRefuse);
        }

        [Fact]
        public void Adresse_et_empreinte_du_serveur_verifiees_avant_d_etre_gardees()
        {
            var m = new PreferencesEnMemoire();
            var s = new ServeurDistant(m);
            string bonne = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)i).ToArray());
            string autre = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());

            Assert.Equal("options.empreinteManquante", s.Enregistrer("jeu.example", "").CleMessage);
            Assert.Equal("options.empreinteInvalide", s.Enregistrer("jeu.example", "pas-une-empreinte").CleMessage);
            Assert.Equal("options.serveurAdresseInvalide", s.Enregistrer("https://jeu.example/", bonne).CleMessage);
            Assert.Equal("", m.Lire(ServeurDistant.CleServeur));

            var ok = s.Enregistrer(" jeu.example ", bonne + " ; " + autre + ", " + bonne);
            Assert.True(ok.Ok);
            Assert.Equal("jeu.example", m.Lire(ServeurDistant.CleServeur));
            Assert.Equal(bonne + "," + autre, m.Lire(ServeurDistant.CleEmpreintes));
            Assert.Equal(new[] { bonne, autre }, Astresang.Launcher.LienTls.LireListe(m.Lire(ServeurDistant.CleEmpreintes)));

            // Le serveur de ce PC : pas d'empreinte à écrire (le serveur la laisse dans le profil).
            Assert.True(s.Enregistrer("", "").Ok);
            Assert.True(ServeurDistant.EstLocale(m.Lire(ServeurDistant.CleServeur)));
        }

        // ─── Second monde par le relais ────────────────────────────────────────────────────

        [Fact]
        public void Le_relais_ouvre_le_port_du_second_monde()
        {
            var ports = RemoteRelay.PortsEnPlus(ReglagesLanceur.Actuels.Liste("relais.ports_en_plus"), 5555);
            Assert.Contains((5605, "jeu-test/1"), ports);
            // Lignes mal écrites ignorées, jamais un port hors bornes.
            Assert.Empty(RemoteRelay.PortsEnPlus(new[] { "", "abc", "=jeu/1", "0=jeu/1", "70000=jeu/1", "50=" }, 5555));
            Assert.Equal(new[] { (5705, "jeu-test/1") }, RemoteRelay.PortsEnPlus(new[] { "50=jeu-test/1" }, 5655)); // une copie décalée
        }
    }
}
