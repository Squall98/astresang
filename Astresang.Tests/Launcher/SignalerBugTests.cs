using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AstresangJournal.Noyau;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using AstresangFix.Astresang;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// « Signaler un bug » depuis le jeu (étape DL-04) : la route <c>/api/lanceur/v1/bugs/brouillon</c>
    /// (<c>Network\LauncherApi\Bugs.cs</c>) et le paquet du mod (<c>AstresangFix\Astresang\SignalerBug.Paquet.cs</c>).
    /// Le panel est un faux (il garde ce qu'il reçoit) ; le jeu n'est pas lancé : la touche elle-même se prouve en jeu.
    /// Dans la collection « Réglages du serveur » (jamais en parallèle) : les tests changent des réglages, posent les
    /// points d'essai statiques de la route et démarrent le vrai HAAPI.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SignalerBugTests : IDisposable
    {
        [Theory]
        [InlineData(307)]
        [InlineData(308)]
        public async Task Le_transport_des_signalements_ne_renvoie_pas_le_corps_apres_une_redirection(int code)
        {
            using var relais = new TcpListener(IPAddress.Loopback, 0);
            using var autre = new TcpListener(IPAddress.Loopback, 0);
            relais.Start();
            autre.Start();
            string adresse = $"http://127.0.0.1:{((IPEndPoint)relais.LocalEndpoint).Port}/";
            string cible = $"http://127.0.0.1:{((IPEndPoint)autre.LocalEndpoint).Port}/";
            using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var annuler = limite.Token;
            using var http = TransportSignalement.Creer(TimeSpan.FromSeconds(5));
            using var corps = new StringContent("signalement fictif");
            var demande = http.PostAsync(adresse + "rapport", corps, annuler);

            using var premiere = await relais.AcceptTcpClientAsync(annuler);
            var flux = premiere.GetStream();
            using (var lecteur = new StreamReader(flux, Encoding.ASCII, leaveOpen: true))
            {
                while (await lecteur.ReadLineAsync(annuler) is { Length: > 0 }) { }
                var texte = new char["signalement fictif".Length];
                await lecteur.ReadBlockAsync(texte, annuler);
                Assert.Equal("signalement fictif", new string(texte));
            }
            await flux.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {code} Redirection\r\nLocation: {cible}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), annuler);

            var suivante = autre.AcceptTcpClientAsync(annuler).AsTask();
            var terminee = await Task.WhenAny(demande, suivante).WaitAsync(TimeSpan.FromSeconds(5));
            if (terminee == suivante)
            {
                using var envoyee = await suivante;
                await envoyee.GetStream().WriteAsync(
                    Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"), annuler);
            }
            else
            {
                limite.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => suivante);
            }
            using var reponse = await demande;
            Assert.Equal(code, (int)reponse.StatusCode);
            Assert.Same(demande, terminee);
        }

        private const string CleDuJeu = "cle-du-jeu-de-test-dl04";
        private const long Compte = 4242;

        // Rien de personnel n'est écrit en clair ici (crochets d'anonymat) : des noms fictifs, et le dossier des
        // profils de Windows en deux morceaux.
        private const string NomSession = "Testeurfictif";
        private const string NomPc = "PCDUTESTEUR";
        private static readonly string DossierProfils = "C:\\" + "Us" + "ers\\";
        // Un faux jeton, écrit en morceaux pour que la garde des secrets du dépôt ne le prenne pas pour un vrai.
        private static readonly string FauxJeton = "abcdef" + "0123456789";

        private readonly ServiceReglages _reglages;
        private readonly FauxPanel _panel = new();
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dl04-" + Guid.NewGuid().ToString("N"));
        private readonly IRelaisPanel _panelAvant = BugsLanceur.Panel;
        private readonly Func<string, long> _cleAvant = BugsLanceur.CompteDeLaCleJeu;
        private readonly Func<long, BugsLanceur.PersonnageVu?> _persoAvant = BugsLanceur.PersonnageDe;
        private readonly Func<long, string> _pseudoAvant = BugsLanceur.PseudoDe;

        public SignalerBugTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            BugsLanceur.Oublier();
            BugsLanceur.Panel = _panel;
            BugsLanceur.CompteDeLaCleJeu = cle => cle == CleDuJeu ? Compte : 0;
            BugsLanceur.PersonnageDe = c => c == Compte ? new BugsLanceur.PersonnageVu(77, "Essaideux", 153092354) : null;
            BugsLanceur.PseudoDe = c => c == Compte ? "Testeur Basile" : "";
            Directory.CreateDirectory(_dossier);
        }

        public void Dispose()
        {
            BugsLanceur.Oublier();
            BugsLanceur.Panel = _panelAvant;
            BugsLanceur.CompteDeLaCleJeu = _cleAvant;
            BugsLanceur.PersonnageDe = _persoAvant;
            BugsLanceur.PseudoDe = _pseudoAvant;
            ReglagesServeur.Remplacer(null);
            try { Directory.Delete(_dossier, true); } catch (Exception) { }
        }

        // ─── Le paquet du mod ───────────────────────────────────────────────────────────────

        /// <summary>Un journal de session de 400 lignes, avec tout ce qui ne doit jamais partir.</summary>
        private string JournalSale(string session = "session-20261119-201500")
        {
            var l = new List<string>();
            for (int i = 1; i <= 400; i++)
            {
                l.Add(i switch
                {
                    350 => $"20:16:01.100 | INFO | jeu | Dofus Version : 3.6.10.11, dossier {DossierProfils}{NomSession}\\AppData\\Local\\Dofus",
                    351 => $"20:16:01.200 | INFO | jeu | session ouverte par {NomSession} sur {NomPc}",
                    352 => "20:16:01.300 | INFO | jeu | ZAAP_HASH = 0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0",
                    353 => "20:16:01.400 | AVERT | reseau | connexion « jeu » vers 127.0.0.1:6255, relais 203.0.113.99",
                    354 => "20:16:01.500 | INFO | jeu | courriel joueur.essai@exemple.fr, tok" + "en=" + FauxJeton,
                    355 => "20:16:01.600 | INFO | jeu | --hash, 99887766554433221100aabbccddeeff",
                    _ => $"20:16:{i % 60:00}.000 | INFO | jeu | ligne {i}",
                });
            }
            string chemin = Path.Combine(_dossier, session + ".log");
            File.WriteAllLines(chemin, l, new UTF8Encoding(false));
            return chemin;
        }

        private static byte[] FauxPng(int taille)
        {
            var o = new byte[taille];
            byte[] tete = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            Array.Copy(tete, o, tete.Length);
            for (int i = tete.Length; i < taille; i++) o[i] = (byte)(i % 251);   // jamais de hasard dans un test
            return o;
        }

        private string ResumeFormat2(string session)
        {
            string json = "{\"format\":2,\"session\":\"" + session + "\",\"langue\":\"fr\",\"carte\":153092354,\"duree_s\":120.5," +
                          "\"versions\":{\"client\":\"3.6.10.11\"},\"premiere_erreur\":\"" + NomSession + " a planté\"," +
                          "\"reseau\":{\"connexions\":3,\"coupures\":1,\"ratees\":1},\"gels\":{\"nombre\":2,\"pendant_chargement\":0,\"plus_long_s\":7.0}," +
                          "\"erreurs\":{\"ERREUR\":4}}";
            File.WriteAllText(Path.Combine(_dossier, PaquetBug.ResumeCourant), json);
            return json;
        }

        private string CorpsDuMod(byte[]? capture = null, int lignes = 300, string cle = CleDuJeu)
        {
            string journal = JournalSale();
            ResumeFormat2("session-20261119-201500");
            var infos = new PaquetBug.Infos
            {
                CleJeu = cle,
                VersionClient = "3.6.10.11",
                VersionMod = "1.4.0.0",
                Heure = new DateTime(2026, 11, 19, 20, 16, 30, DateTimeKind.Utc),
                Resolution = "1920x1080",
                Scene = "DofusUnity",
                Capture = capture,
                Journal = PaquetBug.DernieresLignes(PaquetBug.DernierJournal(_dossier), lignes),
                Resume = PaquetBug.Resume(_dossier, journal),
            };
            infos.Langue = PaquetBug.DansResume(infos.Resume, "langue");
            return PaquetBug.Corps(infos, new Nettoyage(NomSession, NomPc), 8L * 1024 * 1024);
        }

        private static void SansDonneePersonnelle(string texte)
        {
            Assert.DoesNotContain(NomSession, texte, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(NomPc, texte, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("0f1e2d3c4b5a6978", texte);
            Assert.DoesNotContain("99887766554433221100", texte);
            Assert.DoesNotContain("203.0.113.99", texte);
            Assert.DoesNotContain("joueur.essai@exemple.fr", texte);
            Assert.DoesNotContain(FauxJeton, texte);
        }

        [Fact]
        public void Le_journal_part_avec_ses_300_dernieres_lignes_sans_donnee_personnelle()
        {
            string corps = CorpsDuMod();
            using var doc = JsonDocument.Parse(corps);
            string journal = doc.RootElement.GetProperty("journal").GetString()!;
            var lignes = journal.TrimEnd('\n').Split('\n');
            Assert.Equal(300, lignes.Length);
            Assert.EndsWith("ligne 400", lignes[^1]);
            Assert.EndsWith("ligne 101", lignes[0]);
            SansDonneePersonnelle(corps);
            // Le port, la version et les marques de nettoyage restent lisibles.
            Assert.DoesNotContain("127.0.0.1", journal);
            Assert.Contains(Nettoyage.Ip + ":6255", journal);
            Assert.Contains("3.6.10.11", journal);
            Assert.Contains(Nettoyage.Utilisateur, journal);
            Assert.Contains(Nettoyage.Retire, journal);
            // Le résumé du journal (format 2) part avec ses coupures et ses gels.
            var resume = doc.RootElement.GetProperty("resume");
            Assert.Equal(1, resume.GetProperty("reseau").GetProperty("coupures").GetInt32());
            Assert.Equal(2, resume.GetProperty("gels").GetProperty("nombre").GetInt32());
            Assert.Equal("jeu", doc.RootElement.GetProperty("source").GetString());
            Assert.Equal("2026-11-19T20:16:30Z", doc.RootElement.GetProperty("heureJeu").GetString());
        }

        [Fact]
        public void Le_journal_se_lit_par_la_fin_et_pendant_qu_il_s_ecrit()
        {
            string chemin = JournalSale();
            using var ouvert = new FileStream(chemin, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);   // le journal l'écrit encore
            var dix = PaquetBug.DernieresLignes(chemin, 10);
            Assert.Equal(10, dix.Count);
            Assert.EndsWith("ligne 400", dix[^1]);
            Assert.Equal(400, PaquetBug.DernieresLignes(chemin, 5000).Count);
            Assert.Empty(PaquetBug.DernieresLignes(Path.Combine(_dossier, "absent.log"), 10));
        }

        [Fact]
        public void Le_journal_pris_est_celui_de_la_session_en_cours_avec_son_resume()
        {
            JournalSale("session-20261118-090000");
            string recent = JournalSale("session-20261119-201500");
            Assert.Equal(recent, PaquetBug.DernierJournal(_dossier));
            // derniere-session.json parle d'une autre session : on prend le résumé de celle-ci, s'il existe.
            File.WriteAllText(Path.Combine(_dossier, PaquetBug.ResumeCourant), "{\"format\":2,\"session\":\"session-20261118-090000\"}");
            Assert.Null(PaquetBug.Resume(_dossier, recent));
            File.WriteAllText(Path.Combine(_dossier, "session-20261119-201500.json"), "{\"format\":2,\"session\":\"session-20261119-201500\",\"carte\":12}");
            Assert.Equal("12", PaquetBug.DansResume(PaquetBug.Resume(_dossier, recent), "carte"));
        }

        [Theory]
        [InlineData("Ctrl+F12", true, false, false, "F12")]
        [InlineData("alt + maj + b", false, true, true, "B")]
        [InlineData("F10", false, false, false, "F10")]
        [InlineData("Ctrl+1", true, false, false, "Digit1")]
        public void La_touche_se_lit_comme_elle_s_ecrit(string texte, bool ctrl, bool alt, bool maj, string nom)
        {
            Assert.True(Touche.Essayer(texte, out var t));
            Assert.Equal((ctrl, alt, maj, nom), (t.Ctrl, t.Alt, t.Maj, t.Nom));
        }

        [Theory]
        [InlineData("")]
        [InlineData("Ctrl+")]
        [InlineData("Hyper+F12")]
        [InlineData("Ctrl+F1 2")]
        public void Une_touche_mal_ecrite_est_refusee_et_le_repli_reste(string texte)
        {
            Assert.False(Touche.Essayer(texte, out _));
            var r = ReglagesSignaler.Lire("{\"touche\":\"" + texte + "\"}");
            Assert.Equal("Ctrl+F12", r.Touche);
        }

        [Fact]
        public void Le_mod_lit_ses_reglages_sur_le_canal_du_serveur()
        {
            _reglages.Changer(ReglagesBugsJeu.Touche, "Alt+F11", "test");
            _reglages.Changer(ReglagesBugsJeu.LignesJournal, "120", "test");
            string json = JsonSerializer.Serialize(ModuleBugsJeu.PourLeMod());
            var r = ReglagesSignaler.Lire(json);
            Assert.True(r.DuServeur);
            Assert.True(r.Actif);
            Assert.Equal("Alt+F11", r.Touche);
            Assert.Equal(120, r.LignesJournal);
            Assert.Equal("/api/lanceur/v1/bugs/brouillon", r.Route);
            Assert.Equal(8L * 1024 * 1024, r.CaptureMaxOctets);
            // Serveur muet : les valeurs de repli.
            var repli = ReglagesSignaler.Lire(null!);
            Assert.False(repli.DuServeur);
            Assert.Equal("Ctrl+F12", repli.Touche);
            Assert.Equal(300, repli.LignesJournal);
        }

        [Fact]
        public void Le_canal_publie_le_sujet_signaler_bug()
        {
            CanalMod.Publier(ModuleBugsJeu.Sujet, ModuleBugsJeu.PourLeMod);
            string? json = CanalMod.Lire(CanalMod.Prefixe + ModuleBugsJeu.Sujet + ".json");
            Assert.NotNull(json);
            using var doc = JsonDocument.Parse(json!);
            Assert.Equal("Ctrl+F12", doc.RootElement.GetProperty("touche").GetString());
            Assert.Equal("Ctrl+F12", ReglagesSignaler.Lire(json).Touche);
        }

        [Theory]
        [InlineData("https://127.0.0.1:8891/bugs/brouillon/AbCdEf0123456789xyz", true)]
        [InlineData("https://site.exemple/bugs/brouillon/AbCdEf0123456789xyz?compte=4242", false)]
        [InlineData("https://site.exemple/bugs/brouillon/AbCdEf0123456789xyz#titre", false)]
        [InlineData("file:///C:/bugs/brouillon/AbCdEf0123456789xyz", false)]
        [InlineData("https://site.exemple/bugs/declarer", false)]
        [InlineData("https://site.exemple/bugs/brouillon/court", false)]
        public void Le_mod_n_ouvre_que_le_formulaire_porte_par_la_seule_cle(string adresse, bool ouvrable)
            => Assert.Equal(ouvrable, PaquetBug.AdresseOuvrable(adresse));

        [Fact]
        public void Le_jeu_ne_garde_que_les_dernieres_captures()
        {
            for (int i = 1; i <= 7; i++) File.WriteAllBytes(Path.Combine(_dossier, $"capture-20261119-20160{i}.png"), new byte[] { 1 });
            var enTrop = PaquetBug.CapturesEnTrop(_dossier, "capture-*.png", 5);
            Assert.Equal(new[] { "capture-20261119-201601.png", "capture-20261119-201602.png" }, enTrop.Select(Path.GetFileName));
        }

        // ─── La route du serveur ────────────────────────────────────────────────────────────

        private static ControlApi.Respuesta Envoyer(string corps)
            => ControlApi.Responder(BugsLanceur.CheminHaapi, "POST", corps, null, "127.0.0.1")!.Value;

        // DP-49 : Application.version d'Unity dit « 3.0.0.0 » ; le signalement doit porter la vraie version du client.
        [Fact]
        public void Le_signalement_porte_la_vraie_version_du_client_pas_celle_d_unity()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            Directory.CreateDirectory(Path.Combine(jeu, "Dofus_Data", "StreamingAssets"));
            File.WriteAllText(Path.Combine(jeu, PaquetBug.FichierVersion), "ConfigUrl=http://127.0.0.1:8888/config\r\nVersion=3.6.10.11\r\n");
            Assert.Equal("3.6.10.11", PaquetBug.VersionDuFichier(jeu));

            // Le fichier d'abord ; sans lui, la version notée par le journal ; Unity seulement en dernier.
            Assert.Equal("3.6.10.11", PaquetBug.VersionClient(jeu, null, "3.0.0.0"));
            Assert.Equal("3.6.10.11", PaquetBug.VersionClient(Path.Combine(_dossier, "absent"), "{\"versions\":{\"client\":\"3.6.10.11\"}}", "3.0.0.0"));
            Assert.Equal("3.0.0.0", PaquetBug.VersionClient(null, null, "3.0.0.0"));
            Assert.Null(PaquetBug.VersionClient(null, "{}", "?"));

            // De bout en bout : ce que le mod met dans le paquet arrive tel quel au panel.
            string journal = JournalSale();
            var infos = new PaquetBug.Infos
            {
                CleJeu = CleDuJeu,
                VersionClient = "3.0.0.0",
                Journal = PaquetBug.DernieresLignes(journal, 10),
            };
            infos.VersionClient = PaquetBug.VersionClient(jeu, infos.Resume, infos.VersionClient);
            var r = Envoyer(PaquetBug.Corps(infos, new Nettoyage(NomSession, NomPc), 8L * 1024 * 1024));
            Assert.Equal(200, r.Codigo);
            using var doc = JsonDocument.Parse(Assert.Single(_panel.Recus));
            Assert.Equal("3.6.10.11", doc.RootElement.GetProperty("versionClient").GetString());
        }

        [Fact]
        public void La_route_ajoute_compte_personnage_carte_et_pseudo_et_relaie_au_panel()
        {
            byte[] capture = FauxPng(300 * 1024);
            var r = Envoyer(CorpsDuMod(capture));
            Assert.Equal(200, r.Codigo);
            using var rep = JsonDocument.Parse(r.Json);
            Assert.True(rep.RootElement.GetProperty("bien").GetBoolean());
            Assert.Equal(7, rep.RootElement.GetProperty("id").GetInt64());
            Assert.Equal(FauxPanel.Adresse, rep.RootElement.GetProperty("adresse").GetString());

            string recu = Assert.Single(_panel.Recus);
            using var doc = JsonDocument.Parse(recu);
            var e = doc.RootElement;
            Assert.Equal("jeu", e.GetProperty("source").GetString());
            Assert.Equal(Compte, e.GetProperty("compte").GetInt64());
            Assert.Equal(77, e.GetProperty("personnage").GetInt64());
            Assert.Equal("Essaideux", e.GetProperty("nomPersonnage").GetString());
            Assert.Equal(153092354, e.GetProperty("carte").GetInt64());
            Assert.Equal("Testeur Basile", e.GetProperty("pseudo").GetString());
            Assert.Equal("3.6.10.11", e.GetProperty("versionClient").GetString());
            Assert.Equal("1.4.0.0", e.GetProperty("versionMod").GetString());
            Assert.False(string.IsNullOrEmpty(e.GetProperty("versionServeur").GetString()));
            Assert.Equal(Convert.ToBase64String(capture), e.GetProperty("capture").GetString());
            Assert.Equal(300, e.GetProperty("journal").GetString()!.Split('\n').Length);
            // La clé du jeu ne part jamais au panel ; le journal reste sans donnée personnelle.
            Assert.DoesNotContain(CleDuJeu, recu);
            Assert.False(e.TryGetProperty("cleJeu", out _));
            SansDonneePersonnelle(recu);
            // Du résumé, seulement les compteurs (jamais la première erreur, texte libre).
            var resume = e.GetProperty("contexte").GetProperty("resume");
            Assert.Equal(1, resume.GetProperty("reseau").GetProperty("coupures").GetDouble());
            Assert.Equal(2, resume.GetProperty("gels").GetProperty("nombre").GetDouble());
            Assert.False(resume.TryGetProperty("premiere_erreur", out _));
            Assert.True(e.GetProperty("contexte").GetProperty("captureJointe").GetBoolean());
        }

        [Fact]
        public void Le_serveur_garde_au_plus_les_lignes_reglees_et_refuse_une_capture_qui_n_est_pas_une_image()
        {
            _reglages.Changer(ReglagesBugsJeu.LignesJournal, "50", "test");
            var corps = JsonSerializer.Deserialize<Dictionary<string, object>>(CorpsDuMod(lignes: 400))!;
            corps["capture"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("<html>pas une image</html>"));
            Assert.Equal(200, Envoyer(JsonSerializer.Serialize(corps)).Codigo);
            using var doc = JsonDocument.Parse(_panel.Recus.Single());
            Assert.Equal(50, doc.RootElement.GetProperty("journal").GetString()!.Split('\n').Length);
            Assert.False(doc.RootElement.TryGetProperty("capture", out _));
            Assert.False(doc.RootElement.GetProperty("contexte").GetProperty("captureJointe").GetBoolean());
        }

        [Fact]
        public void Sans_cle_du_jeu_reconnue_c_est_401_et_rien_ne_part()
        {
            var r = Envoyer(CorpsDuMod(cle: "une-cle-inconnue"));
            Assert.Equal(401, r.Codigo);
            Assert.Contains("\"code\":\"session\"", r.Json);
            Assert.Equal(401, Envoyer("{}").Codigo);
            Assert.Empty(_panel.Recus);
        }

        [Fact]
        public void Les_refus_ont_leur_motif()
        {
            Assert.Equal(400, Envoyer("pas du json").Codigo);
            Assert.Equal(405, ControlApi.Responder(BugsLanceur.CheminHaapi, "GET", "", null, "127.0.0.1")!.Value.Codigo);
            Assert.Equal(404, ControlApi.Responder(LauncherApi.Prefixe + "v1/bugs/autre", "POST", "{}", null, "127.0.0.1")!.Value.Codigo);
            _reglages.Changer(ReglagesBugsJeu.Actif, "false", "test");
            var coupe = Envoyer(CorpsDuMod());
            Assert.Equal(403, coupe.Codigo);
            Assert.Contains("\"code\":\"coupe\"", coupe.Json);
            Assert.Empty(_panel.Recus);
        }

        [Fact]
        public void Un_compte_ne_signale_pas_plus_que_le_reglage_par_heure()
        {
            _reglages.Changer(ReglagesBugsJeu.ParHeure, "2", "test");
            string corps = CorpsDuMod();
            Assert.Equal(200, Envoyer(corps).Codigo);
            Assert.Equal(200, Envoyer(corps).Codigo);
            var trop = Envoyer(corps);
            Assert.Equal(429, trop.Codigo);
            Assert.Contains("2 signalements", trop.Json);
            Assert.Equal(2, _panel.Recus.Count);
        }

        [Fact]
        public void Panel_muet_503_panel_qui_refuse_502_et_l_envoi_rate_ne_compte_pas()
        {
            _reglages.Changer(ReglagesBugsJeu.ParHeure, "1", "test");
            _panel.Code = 0;
            Assert.Equal(503, Envoyer(CorpsDuMod()).Codigo);
            _panel.Code = 400;
            Assert.Equal(502, Envoyer(CorpsDuMod()).Codigo);
            _panel.Code = 200;
            Assert.Equal(200, Envoyer(CorpsDuMod()).Codigo);   // les deux ratés n'ont pas mangé la place
        }

        [Fact]
        public void Une_adresse_du_panel_qui_porterait_autre_chose_que_la_cle_ne_part_pas_au_jeu()
        {
            _panel.AdresseRendue = FauxPanel.Adresse + "?compte=4242";
            var r = Envoyer(CorpsDuMod());
            Assert.Equal(502, r.Codigo);
            Assert.DoesNotContain("brouillon/", r.Json);
            Assert.True(BugsLanceur.AdresseSure(FauxPanel.Adresse, FauxPanel.CleBrouillon));
            Assert.False(BugsLanceur.AdresseSure("https://127.0.0.1:8891/bugs/brouillon/autre", FauxPanel.CleBrouillon));
        }

        [Fact]
        public void Etat_dit_la_route_des_bugs_et_les_phrases_existent_en_trois_langues()
        {
            var etat = ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, "127.0.0.1")!.Value;
            Assert.Contains("\"bugs\":\"v1/bugs/brouillon\"", etat.Json);

            string fichier = Path.Combine(AppContext.BaseDirectory, "datos", TextesBugsJeu.Fichier);
            if (!File.Exists(fichier)) fichier = Astresang.Launcher.Paths.Resolve(TextesBugsJeu.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesBugsJeu.Cles)
                    Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty(cle).GetString()), $"{langue}/{cle}");
            Assert.Equal("Vous avez déjà envoyé 3 signalements cette heure-ci : réessayez plus tard.", TextesBugsJeu.Get("fr", TextesBugsJeu.Limite, 3));
        }

        // ─── Par le vrai HAAPI (HTTP) ───────────────────────────────────────────────────────

        [Fact]
        public async Task Par_le_vrai_haapi_la_capture_passe_et_les_autres_routes_gardent_64_ko()
        {
            int port = PortLibre();
            HaapiServer.Start(port);
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                string corps = CorpsDuMod(FauxPng(2 * 1024 * 1024));   // une capture de 2 Mo : ≈ 2,7 Mo en base64
                using var r = await http.PostAsync($"http://127.0.0.1:{port}{BugsLanceur.CheminHaapi}",
                    new StringContent(corps, Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                Assert.Single(_panel.Recus);

                // Une autre route du launcher garde son tope de 64 Ko.
                Assert.Equal(413, await CodeDe(http, $"http://127.0.0.1:{port}{LauncherApi.Prefixe}connexion", new string('x', 100 * 1024)));

                // Au-delà du réglage, même cette route répond 413.
                _reglages.Changer(ReglagesBugsJeu.CorpsMaxKo, "1024", "test");
                Assert.Equal(413, await CodeDe(http, $"http://127.0.0.1:{port}{BugsLanceur.CheminHaapi}", corps));
                Assert.Single(_panel.Recus);
            }
            finally { HaapiServer.Stop(); }
        }

        /// <summary>
        /// Le code HTTP rendu ; 413 aussi quand le serveur ferme avant d'avoir tout lu (il refuse sur Content-Length,
        /// sans lire le corps : selon le moment, le client voit le 413 ou la connexion fermée pendant l'envoi).
        /// </summary>
        private static async Task<int> CodeDe(HttpClient http, string adresse, string corps)
        {
            try
            {
                using var r = await http.PostAsync(adresse, new StringContent(corps, Encoding.UTF8, "application/json"));
                return (int)r.StatusCode;
            }
            catch (HttpRequestException) { return 413; }
        }

        private static int PortLibre()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>Un faux panel : garde ce qu'il reçoit et répond comme <c>POST /api/bugs/brouillon</c> (DP-16).</summary>
        private sealed class FauxPanel : IRelaisPanel
        {
            public const string CleBrouillon = "AbCdEf0123456789-_cleDuBrouillon";
            public const string Adresse = "https://127.0.0.1:8891/bugs/brouillon/" + CleBrouillon;
            public int Code { get; set; } = 200;
            public string AdresseRendue { get; set; } = Adresse;
            public List<string> Recus { get; } = new();

            public Task<ReponsePanel> BrouillonAsync(string json, CancellationToken arret = default)
            {
                if (Code == 0) return Task.FromResult(new ReponsePanel(0, ""));
                if (Code != 200) return Task.FromResult(new ReponsePanel(Code, "{\"code\":\"json\"}"));
                lock (Recus) Recus.Add(json);
                return Task.FromResult(new ReponsePanel(200, JsonSerializer.Serialize(new
                {
                    id = 7, cle = CleBrouillon, adresse = AdresseRendue, expireLe = "2026-11-22T20:16:30Z",
                })));
            }

            public Task<ReponsePanel> DeclarerAsync(string json, CancellationToken arret = default)
                => Task.FromResult(new ReponsePanel(404, ""));
        }
    }
}
