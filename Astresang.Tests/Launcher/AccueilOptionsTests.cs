using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Astresang.Launcher;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Accueil;
using Astresang.Launcher.UI.Options;
using Astresang.Server.Network;
using Xunit;
using Button = Avalonia.Controls.Button;
using RadioButton = Avalonia.Controls.RadioButton;
using Control = Avalonia.Controls.Control;
using ContentControl = Avalonia.Controls.ContentControl;
using TextBox = Avalonia.Controls.TextBox;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// L'accueil et les options du launcher (étape DL-07) : la route « vitrine » du serveur, la source de l'accueil
    /// (vitrine + actualités DP-18), les options du joueur, l'entrée directe, la fenêtre réduite pendant le jeu, le fond
    /// animé, et le serveur arrêté qui dit « hors ligne » sans geler la fenêtre. Captures dans
    /// <c>capturas-lanzador\dl07-*.png</c> (dossier ignoré par git, recopié dans le dossier de l'étape).
    /// </summary>
    [Collection("Liens du launcher")] // D1b-224 : LiensAppris est partagé
    public sealed class AccueilOptionsTests
    {
        private const string Ok = "{\"etat\":\"ok\",\"jeton\":\"jeton-1\",\"memoriser\":true,\"compte\":{\"id\":3,\"pseudo\":\"Liora\",\"role\":1,\"deuxFa\":false},\"gele\":false,\"messageGel\":\"\",\"emailManquant\":false}";
        private const string Persos = "{\"personajes\":[{\"id\":11,\"nombre\":\"Kaelith\",\"nivel\":200,\"raza\":7,\"sexo\":0,\"aspecto\":\"\"},{\"id\":12,\"nombre\":\"Brindille\",\"nivel\":186,\"raza\":9,\"sexo\":1,\"aspecto\":\"\"}]}";
        private const string Vitrine = "{\"enLigne\":true,\"version\":\"3.6.10.10\",\"ouverture\":\"beta_ouverte\",\"maintenance\":false,\"message\":\"\",\"joueurs\":42,\"plafond\":0,\"redemarrage\":{\"dansSecondes\":725,\"motif\":\"mise à jour V190\"}}";
        private const string Actus = "{\"version\":1,\"actualites\":[" +
            "{\"id\":2,\"genre\":\"notes\",\"titre\":\"Correctifs du Kolizéum\",\"resume\":\"Le Kolizéum ne plante plus en fin de combat · Les files d'attente se vident à la déconnexion\",\"version\":\"V70\",\"publieLe\":\"2026-11-19T12:14:35Z\",\"lien\":\"https://site.essai/actualites/2\"}," +
            "{\"id\":1,\"genre\":\"actualite\",\"titre\":\"Les Failles s'ouvrent\",\"resume\":\"Trois salles, un boss, et les premiers Altérés : rendez-vous ce soir.\",\"version\":\"\",\"publieLe\":\"2026-11-18T18:00:00Z\",\"lien\":\"https://site.essai/actualites/1\"}]," +
            "\"derniereNote\":{\"id\":2,\"genre\":\"notes\",\"titre\":\"Correctifs du Kolizéum\",\"resume\":\"Le Kolizéum ne plante plus en fin de combat · Les files d'attente se vident à la déconnexion\",\"version\":\"V70\",\"publieLe\":\"2026-11-19T12:14:35Z\",\"lien\":\"https://site.essai/actualites/2\"}}";

        private static TextesLanceur T => TextesLanceur.Actuels;

        /// <summary>Les réglages du launcher, avec des liens d'essai (jamais une vraie adresse).</summary>
        private static ReglagesLanceur ReglagesAvecLiens()
        {
            var racine = FichierJson.Embarque(ReglagesLanceur.Fichier);
            FichierJson.Fusionner(racine, JsonNode.Parse("{\"liens\":{\"site\":\"https://site.essai\",\"voter\":\"https://vote.essai/astresang\",\"discord\":\"https://discord.essai/x\",\"streams\":\"\"}}")!.AsObject());
            return new ReglagesLanceur(racine);
        }

        /// <summary>Un site de théâtre.</summary>
        private sealed class FauxSite : ITransportSite
        {
            public (bool, int, string) Reponse { get; set; } = (true, 200, Actus);
            public List<string> Adresses { get; } = new();
            public Task<(bool Arrivee, int Http, string Json)> Lire(string adresse, TimeSpan delai, CancellationToken annuler)
            {
                lock (Adresses) Adresses.Add(adresse);
                return Task.FromResult(Reponse);
            }
        }

        /// <summary>Un fil qui ne répond qu'au bout de <c>attente</c> (serveur qui ne répond plus) puis se tait.</summary>
        private sealed class TransportLent : ITransportLanceur
        {
            public TimeSpan Attente { get; init; } = TimeSpan.FromSeconds(1.5);
            public int? Fil { get; set; }
            public bool SurLeFil { get; private set; }
            public async Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod methode, string route, string corps, TimeSpan delai, CancellationToken annuler)
            {
                if (Fil == Environment.CurrentManagedThreadId) SurLeFil = true;
                Thread.Sleep(Attente); // bloque vraiment le fil qui appelle : s'il était celui de l'interface, elle gèlerait
                await Task.Yield();
                return (false, 0, "");
            }
        }

        // ─── La route « vitrine » du serveur ─────────────────────────────────────────────────

        [Fact]
        public void Vitrine_du_serveur_dit_ouverture_maintenance_joueurs_et_redémarrage()
        {
            var avant = Astresang.Server.Network.Vitrine.Essai;
            try
            {
                Astresang.Server.Network.Vitrine.Essai = () => new Astresang.Server.Network.Vitrine.EtatVitrine("beta_ouverte", true, "Retour vers 18 h.", 7, 50, 90, "mise à jour");
                var r = LauncherApi.Responder(LauncherApi.Prefixe + "vitrine", "GET", "", "127.0.0.1");
                Assert.Equal(200, r.Codigo);
                using var doc = JsonDocument.Parse(r.Json);
                var c = doc.RootElement;
                Assert.True(c.GetProperty("enLigne").GetBoolean());
                Assert.Equal(Contract.Version, c.GetProperty("version").GetString());
                Assert.Equal("beta_ouverte", c.GetProperty("ouverture").GetString());
                Assert.True(c.GetProperty("maintenance").GetBoolean());
                Assert.Equal("Retour vers 18 h.", c.GetProperty("message").GetString());
                Assert.Equal(7, c.GetProperty("joueurs").GetInt32());
                Assert.Equal(50, c.GetProperty("plafond").GetInt64());
                Assert.Equal(90, c.GetProperty("redemarrage").GetProperty("dansSecondes").GetInt32());
                Assert.Equal("mise à jour", c.GetProperty("redemarrage").GetProperty("motif").GetString());

                // Joueurs cachés par le panel, pas de redémarrage : null.
                Astresang.Server.Network.Vitrine.Essai = () => new Astresang.Server.Network.Vitrine.EtatVitrine("ouvert", false, "", null, 0, null, "");
                using var doc2 = JsonDocument.Parse(LauncherApi.Responder(LauncherApi.Prefixe + "vitrine", "GET", "", "127.0.0.1").Json);
                Assert.Equal(JsonValueKind.Null, doc2.RootElement.GetProperty("joueurs").ValueKind);
                Assert.Equal(JsonValueKind.Null, doc2.RootElement.GetProperty("redemarrage").ValueKind);
            }
            finally { Astresang.Server.Network.Vitrine.Essai = avant; }
        }

        [Fact]
        public void Vitrine_du_vrai_serveur_ne_lève_jamais_et_ne_dit_rien_d_un_compte()
        {
            var e = Astresang.Server.Network.Vitrine.Lire();
            Assert.NotNull(e.Ouverture);
            string json = JsonSerializer.Serialize(Astresang.Server.Network.Vitrine.Corps(e));
            foreach (string interdit in new[] { "compte", "jeton", "staff", "ip", "pseudo" })
                Assert.DoesNotContain("\"" + interdit, json, StringComparison.OrdinalIgnoreCase);
            // La vitrine est publique : pas de jeton, et un POST aussi répond (le launcher fait un GET).
            Assert.Equal(200, LauncherApi.Responder(LauncherApi.Prefixe + "vitrine", "POST", "{}", "127.0.0.1").Codigo);
        }

        // ─── La source de l'accueil, sans écran ──────────────────────────────────────────────

        [Fact]
        public async Task Source_lit_la_vitrine_et_compte_à_rebours_le_redémarrage()
        {
            var maintenant = new DateTime(2026, 11, 19, 22, 0, 0, DateTimeKind.Utc);
            var f = new FauxTransport().Repondre("vitrine", 200, Vitrine);
            using var s = new SourceAccueil(f, new FauxSite(), ReglagesAvecLiens(), a => a(), () => maintenant);
            await s.LireVitrine();
            Assert.True(s.EnLigne);
            Assert.False(s.SansVitrine);
            Assert.Equal("beta_ouverte", s.Ouverture);
            Assert.Equal(42, s.Joueurs);
            Assert.Equal(TimeSpan.FromSeconds(725), s.ResteAvantRedemarrage);
            maintenant = maintenant.AddSeconds(25);
            Assert.Equal(TimeSpan.FromSeconds(700), s.ResteAvantRedemarrage);
            maintenant = maintenant.AddHours(1);
            Assert.Equal(TimeSpan.Zero, s.ResteAvantRedemarrage); // jamais négatif
            Assert.Equal("mise à jour V190", s.MotifRedemarrage);

            // Un ancien serveur sans vitrine (405) : en ligne, sans détails.
            var vieux = new FauxTransport().Repondre("vitrine", 405, "{\"code\":\"methode\",\"message\":\"x\"}");
            using var s2 = new SourceAccueil(vieux, new FauxSite(), ReglagesAvecLiens(), a => a());
            await s2.LireVitrine();
            Assert.True(s2.EnLigne);
            Assert.True(s2.SansVitrine);
            Assert.Null(s2.Joueurs);

            // Serveur muet : hors ligne.
            using var s3 = new SourceAccueil(new FauxTransport(), new FauxSite(), ReglagesAvecLiens(), a => a());
            await s3.LireVitrine();
            Assert.False(s3.EnLigne);
        }

        [Fact]
        public async Task Source_lit_les_actualités_du_site_et_garde_la_liste_si_le_site_se_tait()
        {
            var site = new FauxSite();
            using var s = new SourceAccueil(new FauxTransport(), site, ReglagesAvecLiens(), a => a());
            Assert.Equal("https://site.essai/api/launcher/actualites", s.AdresseActualites);
            await s.LireActualites();
            Assert.Equal(EtatActualites.Pretes, s.Actualites);
            Assert.Equal(2, s.Liste.Count);
            Assert.True(s.Liste[0].EstNote);
            Assert.Equal("V70", s.DerniereNote!.Version);
            Assert.Equal(new DateTime(2026, 11, 19, 12, 14, 35, DateTimeKind.Utc), s.Liste[0].PublieLe);

            site.Reponse = (false, 0, "");
            await s.LireActualites();
            Assert.Equal(EtatActualites.Indisponibles, s.Actualites);
            Assert.Equal(2, s.Liste.Count);

            // Sans site réglé (ni appris du serveur, ni site local) : aucun appel.
            var vide = new FauxSite();
            var sansSite = FichierJson.Embarque(ReglagesLanceur.Fichier);
            FichierJson.Fusionner(sansSite, JsonNode.Parse("{\"liens\":{\"site\":\"\",\"site_local\":\"\"}}")!.AsObject());
            using var s2 = new SourceAccueil(new FauxTransport(), vide, new ReglagesLanceur(sansSite), a => a());
            await s2.LireActualites();
            Assert.Equal(EtatActualites.SansAdresse, s2.Actualites);
            Assert.Empty(vide.Adresses);

            // Seulement http(s) : une adresse « file: » ou « javascript: » n'est jamais ouverte.
            Assert.False(SourceAccueil.LienSur("file:///C:/Windows/notepad.exe"));
            Assert.False(SourceAccueil.LienSur("javascript:alert(1)"));
            Assert.True(SourceAccueil.LienSur("https://site.essai/actualites/1"));
        }

        [Fact]
        public void Serveur_arrêté_la_lecture_ne_bloque_jamais_celui_qui_appelle()
        {
            var lent = new TransportLent { Attente = TimeSpan.FromSeconds(1.5) };
            using var s = new SourceAccueil(lent, new FauxSite(), ReglagesLanceur.Actuels, a => a());
            lent.Fil = Environment.CurrentManagedThreadId;
            var montre = Stopwatch.StartNew();
            var t = s.LireVitrine();
            Assert.True(montre.ElapsedMilliseconds < 500, $"l'appel a bloqué {montre.ElapsedMilliseconds} ms");
            Assert.True(t.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(lent.SurLeFil);
            Assert.False(s.EnLigne);
        }

        // ─── Les options du joueur ───────────────────────────────────────────────────────────

        [Fact]
        public void Options_ont_leurs_valeurs_de_départ_puis_gardent_le_choix_du_joueur()
        {
            var m = new PreferencesEnMemoire();
            var o = new OptionsJoueur(m, ReglagesLanceur.Actuels);
            Assert.False(o.Musique);                    // jamais de son sans le demander
            Assert.True(o.FondAnime);
            Assert.Equal(PendantLeJeu.Reduire, o.PendantJeu);
            Assert.False(o.EntreeDirecte);
            Assert.Equal(QualiteDecors.Standard, o.Qualite);
            Assert.Null(o.DernierPersonnage);

            int changements = 0;
            o.Change += () => changements++;
            o.Musique = true; o.FondAnime = false; o.PendantJeu = PendantLeJeu.Rester; o.EntreeDirecte = true; o.Qualite = QualiteDecors.QuatreK;
            Assert.Equal(5, changements);

            var relu = new OptionsJoueur(m, ReglagesLanceur.Actuels);
            Assert.True(relu.Musique);
            Assert.False(relu.FondAnime);
            Assert.Equal(PendantLeJeu.Rester, relu.PendantJeu);
            Assert.True(relu.EntreeDirecte);
            Assert.Equal(QualiteDecors.QuatreK, relu.Qualite);
            // HD/4K : les clés que le lancement lit déjà (une seule à la fois).
            Assert.Equal("1", m.Lire("pack4k"));
            Assert.Equal("0", m.Lire("packHd"));
            relu.Qualite = QualiteDecors.Hd;
            Assert.Equal("1", m.Lire("packHd"));
            Assert.Equal("0", m.Lire("pack4k"));

            // Les valeurs de départ viennent du fichier de réglages.
            var r = new ReglagesLanceur(JsonNode.Parse("{\"options\":{\"musique\":true,\"fond\":\"fixe\",\"pendant_jeu\":\"rester\",\"entree_directe\":true}}")!.AsObject());
            var d = new OptionsJoueur(new PreferencesEnMemoire(), r);
            Assert.True(d.Musique); Assert.False(d.FondAnime); Assert.Equal(PendantLeJeu.Rester, d.PendantJeu); Assert.True(d.EntreeDirecte);
        }

        [Fact]
        public async Task Entrée_directe_donne_le_personnage_au_jeu_et_retient_le_dernier()
        {
            var o = new OptionsJoueur(new PreferencesEnMemoire(), ReglagesLanceur.Actuels);
            long? choisi = 12;
            var services = new ServicesLancement { Client = new ClientLanceur(new FauxTransport()), Chercheur = new ChercheurClient(new PreferencesEnMemoire(), null, () => "") };
            var chaine = EtapeEntreeDirecte.Brancher(EtapesParDefaut.Chaine(services), o, ReglagesLanceur.Actuels, () => choisi);
            Assert.Equal(EtapeEntreeDirecte.NomEtape, chaine.Noms[chaine.Noms.ToList().IndexOf(EtapesParDefaut.Arguments) + 1]);
            Assert.True(T.A("lancement.etape." + EtapeEntreeDirecte.NomEtape));

            var etape = new EtapeEntreeDirecte(o, ReglagesLanceur.Actuels, () => choisi);
            var c = new ContexteLancement();
            await etape.Executer(c, default);
            Assert.Equal(12, o.DernierPersonnage);
            Assert.False(c.Environnement.ContainsKey(etape.Variable)); // option coupée : le jeu montre le choix

            o.EntreeDirecte = true;
            var c2 = new ContexteLancement();
            await etape.Executer(c2, default);
            Assert.Equal("12", c2.Environnement[etape.Variable]);
            Assert.Equal("ASTRESANG_ENTREE_DIRECTE", etape.Variable);

            choisi = null;
            var c3 = new ContexteLancement();
            await etape.Executer(c3, default);
            Assert.False(c3.Environnement.ContainsKey(etape.Variable));
            Assert.Equal(12, o.DernierPersonnage);
        }

        [Fact]
        public void Aucun_texte_affiché_dans_le_code_de_l_accueil_et_des_options()
        {
            string racine = SocleLanceurTests.RacineDeLaSolution();
            foreach (string dossier in new[] { Path.Combine("UI", "Accueil"), Path.Combine("UI", "Options") })
                foreach (string f in Directory.GetFiles(Path.Combine(racine, "Astresang.Launcher", dossier), "*.cs"))
                    foreach (string ligne in File.ReadAllLines(f))
                    {
                        string l = ligne.Trim();
                        if (l.StartsWith("//") || l.StartsWith("///") || l.Contains("Console.WriteLine")) continue;
                        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, "\"([^\"\\\\]|\\\\.)*\""))
                        {
                            string s = m.Value.Trim('"');
                            bool phrase = s.Contains(' ') && System.Text.RegularExpressions.Regex.IsMatch(s, "[a-zà-ÿ]{3,} [a-zà-ÿ]{2,}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            Assert.False(phrase, $"{Path.GetFileName(f)} : texte en dur ? {m.Value}");
                        }
                    }
        }

        // ─── La fenêtre (Avalonia sans écran) ────────────────────────────────────────────────

        private sealed class Banc : IDisposable
        {
            public FauxTransport F { get; } = new FauxTransport().Repondre("etat", 200, "{\"version\":\"3.6.10.10\",\"comptes\":true}");
            public FauxSite Site { get; } = new();
            public FauxDemarreur D { get; } = new();
            public PreferencesEnMemoire M { get; } = new();
            public FauxJeu Jeu { get; } = new();
            public List<string> Ouverts { get; } = new();
            public ControleurLanceur C { get; }
            public FenetreLanceur Fenetre { get; }
            public ServicesAccueil S { get; }
            public DateTime Maintenant = new(2026, 11, 19, 22, 0, 0, DateTimeKind.Utc);

            public Banc(ReglagesLanceur? reglages = null, ITransportLanceur? transport = null, Action<PreferencesEnMemoire>? avant = null)
            {
                avant?.Invoke(M);
                var r = reglages ?? ReglagesAvecLiens();
                F.FilDeLInterface = Environment.CurrentManagedThreadId;
                var t = transport ?? F;
                var client = new ClientLanceur(t, r);
                var chercheur = new ChercheurClient(M, r, () => Jeu.Dossier);
                var options = new OptionsJoueur(M, r);
                var services = new ServicesLancement { Client = client, Chercheur = chercheur, Demarreur = D, Ecran = () => (1600, 900), DrapeauxPacks = _ => "", EmpreintesTls = () => Array.Empty<string>() };
                ControleurLanceur? c = null;
                c = new ControleurLanceur(client, new SessionLanceur(M), chercheur,
                    () => EtapeEntreeDirecte.Brancher(EtapesParDefaut.Chaine(services), options, r, () => c?.PersonnageChoisi),
                    T, r, a => Dispatcher.UIThread.Post(a));
                C = c;
                S = new ServicesAccueil
                {
                    Source = new SourceAccueil(t, Site, r, a => Dispatcher.UIThread.Post(a), () => Maintenant),
                    Options = options,
                    Musique = new MusiqueLanceur(r),
                    Ouvrir = a => Ouverts.Add(a),
                    Packs = _ => (true, false),
                };
                Fenetre = new FenetreLanceur(C, r, demarrer: false, S) { Width = 1280, Height = 720 };
                Fenetre.Show();
            }

            public void Pomper() => Dispatcher.UIThread.RunJobs();

            public void Dispose()
            {
                Fenetre.Close();
                Jeu.Dispose();
            }
        }

        private static List<string> Textes(Control racine)
        {
            var sortie = new List<string>();
            foreach (var c in racine.GetLogicalDescendants().OfType<Control>().Prepend(racine))
            {
                if (!c.IsEffectivelyVisible) continue;
                string? s = c switch
                {
                    TextBlock t => t.Text ?? string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? Array.Empty<string>()),
                    TextBox tb => tb.Watermark,
                    ContentControl cc when cc.Content is string cs => cs,
                    _ => null,
                };
                if (string.IsNullOrEmpty(s)) continue;
                Assert.DoesNotContain(TextesLanceur.MarqueManquant, s);
                sortie.Add(s);
            }
            return sortie;
        }

        private static void Capture(FenetreLanceur f, string nom)
        {
            Dispatcher.UIThread.RunJobs();
            string dossier = Path.Combine(SocleLanceurTests.RacineDeLaSolution(), "capturas-lanzador");
            Directory.CreateDirectory(dossier);
            f.CaptureRenderedFrame();
            Dispatcher.UIThread.RunJobs();
            var image = f.CaptureRenderedFrame();
            Assert.NotNull(image);
            image!.Save(Path.Combine(dossier, $"dl07-{nom}.png"));
        }

        private static T2 Trouver<T2>(Control racine, string nom) where T2 : Control
            => racine.GetLogicalDescendants().OfType<T2>().First(c => c.Name == nom);

        private static void Cliquer(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        [AvaloniaFact]
        public async Task Accueil_vivant_actualités_état_joueurs_rebours_liens_et_rappel()
        {
            using var b = new Banc();
            b.F.Repondre("vitrine", 200, Vitrine);
            await b.C.SonderServeur();
            await b.S.Source.LireVitrine();
            await b.S.Source.LireActualites();
            b.Pomper();

            var textes = Textes(b.Fenetre);
            Assert.Contains(T.T("accueil.ouverture.beta_ouverte"), textes);
            Assert.Contains(T.T("accueil.joueurs", 42), textes);
            Assert.Contains(T.T("accueil.redemarrageMotif", T.T("accueil.rebours.minutes", 12, 5), "mise à jour V190"), textes);
            Assert.Contains(T.T("accueil.derniereMajVersion", "V70"), textes);
            Assert.Contains("Les Failles s'ouvrent", textes);
            Assert.Contains(T.T("accueil.rappelSite", "site.essai"), textes);
            Assert.Contains(T.T("accueil.rappelLauncher"), textes);
            Assert.Contains(T.T("nav.voter"), textes);
            Assert.DoesNotContain(b.Fenetre.GetLogicalDescendants().OfType<Button>(), x => x.Name == "LienAccueilstreams"); // pas d'adresse : pas de bouton
            Assert.False(b.F.AppeleSurLeFilDeLInterface);
            Capture(b.Fenetre, "accueil");

            // Le compte à rebours avance sans rien redemander au serveur.
            int appels = b.F.Nombre("vitrine");
            b.Maintenant = b.Maintenant.AddSeconds(65);
            b.Fenetre.EcranDe(EcranId.Accueil).Actualiser();
            Assert.Contains(T.T("accueil.redemarrageMotif", T.T("accueil.rebours.minutes", 11, 0), "mise à jour V190"), Textes(b.Fenetre));
            Assert.Equal(appels, b.F.Nombre("vitrine"));

            // Les liens s'ouvrent dans le navigateur (ici : notés).
            Cliquer(Trouver<Button>(b.Fenetre, "BoutonLireNotes"));
            Cliquer(Trouver<Button>(b.Fenetre, "Actualite1"));
            Cliquer(Trouver<Button>(b.Fenetre, "LienAccueildiscord"));
            Assert.Equal(new[] { "https://site.essai/actualites/2", "https://site.essai/actualites/1", "https://discord.essai/x" }, b.Ouverts);
        }

        [AvaloniaFact]
        public async Task Accueil_maintenance_avec_le_message_du_panel()
        {
            using var b = new Banc();
            b.F.Repondre("vitrine", 200, "{\"enLigne\":true,\"ouverture\":\"ouvert\",\"maintenance\":true,\"message\":\"Retour vers 18 h.\",\"joueurs\":null,\"plafond\":0,\"redemarrage\":null}");
            await b.C.SonderServeur();
            await b.S.Source.LireVitrine();
            b.Pomper();
            var textes = Textes(b.Fenetre);
            Assert.Contains(T.T("accueil.maintenance"), textes);
            Assert.Contains("Retour vers 18 h.", textes);
            Assert.False(Trouver<TextBlock>(b.Fenetre, "JoueursEnJeu").IsVisible); // joueurs cachés par le panel
            Assert.False(Trouver<TextBlock>(b.Fenetre, "CompteARebours").IsVisible);
            Capture(b.Fenetre, "maintenance");
        }

        /// <summary>
        /// La preuve « serveur arrêté » : un vrai port fermé sur 127.0.0.1 (le vrai fil HTTP, rien de faux) ; la fenêtre
        /// reste vivante pendant les essais et finit par dire « hors ligne » partout.
        /// </summary>
        [AvaloniaFact]
        public async Task Serveur_arrêté_hors_ligne_sans_gel()
        {
            using var reservation = LancementRapideTests.ReserverPortFerme();
            int port = ((IPEndPoint)reservation.LocalEndPoint!).Port;
            var vrai = new TransportHttp { Base = $"http://127.0.0.1:{port}" };
            using var b = new Banc(transport: vrai);

            var montre = Stopwatch.StartNew();
            var sonde = b.C.SonderServeur();
            var vitrine = b.S.Source.LireVitrine();
            long lancement = montre.ElapsedMilliseconds;
            // Pendant que les appels attendent, le fil de l'interface tourne : on le fait travailler 20 fois.
            int tours = 0;
            while (!(sonde.IsCompleted && vitrine.IsCompleted) && montre.Elapsed < TimeSpan.FromSeconds(20))
            {
                var t0 = Stopwatch.StartNew();
                b.Pomper();
                Assert.True(t0.ElapsedMilliseconds < 250, $"le fil de l'interface a été bloqué {t0.ElapsedMilliseconds} ms");
                tours++;
                await Task.Delay(10);
            }
            await sonde; await vitrine;
            b.Pomper();
            Assert.True(lancement < 250, $"lancer les appels a pris {lancement} ms");
            var textes = Textes(b.Fenetre);
            Assert.Contains(T.T("barre.horsLigne"), textes);
            Assert.Contains(T.T("accueil.horsLigne"), textes);
            Assert.False(Trouver<TextBlock>(b.Fenetre, "JoueursEnJeu").IsVisible);
            string nom = $"hors-ligne-{Guid.NewGuid():N}";
            File.WriteAllText(Path.Combine(Path.GetTempPath(), $"dl07-{nom}.txt"), $"port {port} ; appels lancés en {lancement} ms ; {tours} tours du fil de l'interface ; fin en {montre.ElapsedMilliseconds} ms");
            Capture(b.Fenetre, nom);

            // Même quand le serveur bloque longtemps sans répondre, la fenêtre ne gèle pas.
            var lent = new TransportLent { Attente = TimeSpan.FromSeconds(1.2), Fil = Environment.CurrentManagedThreadId };
            using var b2 = new Banc(transport: lent);
            var m2 = Stopwatch.StartNew();
            var v2 = b2.S.Source.LireVitrine();
            var s2 = b2.C.SonderServeur();
            Assert.True(m2.ElapsedMilliseconds < 250, $"lancer les appels a pris {m2.ElapsedMilliseconds} ms");
            while (!(v2.IsCompleted && s2.IsCompleted) && m2.Elapsed < TimeSpan.FromSeconds(20)) { b2.Pomper(); await Task.Delay(10); }
            await v2; await s2;
            b2.Pomper();
            Assert.False(lent.SurLeFil);
            Assert.Contains(T.T("accueil.horsLigne"), Textes(b2.Fenetre));
        }

        [AvaloniaFact]
        public async Task Launcher_réduit_pendant_la_partie_puis_revient()
        {
            using var b = new Banc();
            b.F.Repondre("connexion", 200, Ok).Repondre("personnages", 200, Persos)
               .Repondre("ticket", 200, "{\"instancia\":9,\"hash\":\"" + new string('b', 64) + "\",\"expireDans\":60,\"compte\":3,\"role\":1}")
               .Repondre("fin", 200, "{\"bien\":true}");
            await b.C.SeConnecter("lina", "mdp", true);
            b.Pomper();
            b.Fenetre.Fond?.Activer(true);
            Assert.Equal(WindowState.Normal, b.Fenetre.WindowState);

            await b.C.Jouer();
            b.Pomper();
            Assert.True(b.C.EnJeu, b.C.Message);
            Assert.Equal(WindowState.Minimized, b.Fenetre.WindowState);
            Assert.True(b.Fenetre.Comportement.ReduitParLeLancement);
            Assert.False(b.Fenetre.Fond?.Actif ?? false); // rien ne tourne pendant la partie
            Assert.Equal(11, b.S.Options.DernierPersonnage);

            b.D.Fermer();
            for (int i = 0; i < 50 && b.C.EnJeu; i++) { await Task.Delay(20); b.Pomper(); }
            Assert.False(b.C.EnJeu);
            Assert.Equal(WindowState.Normal, b.Fenetre.WindowState);
            Assert.True(b.Fenetre.Fond?.Actif ?? true);
            Assert.Equal(1, b.F.Nombre("fin"));
        }

        [AvaloniaFact]
        public async Task Option_rester_garde_la_fenêtre_et_entrée_directe_passe_le_personnage()
        {
            using var b = new Banc(avant: m => { m.Ecrire(OptionsJoueur.ClePendantJeu, "rester"); m.Ecrire(OptionsJoueur.CleEntreeDirecte, "1"); m.Ecrire(OptionsJoueur.CleDernierPersonnage, "12"); });
            b.F.Repondre("connexion", 200, Ok).Repondre("personnages", 200, Persos)
               .Repondre("ticket", 200, "{\"instancia\":9,\"hash\":\"" + new string('b', 64) + "\",\"expireDans\":60,\"compte\":3,\"role\":1}")
               .Repondre("fin", 200, "{\"bien\":true}");
            await b.C.SeConnecter("lina", "mdp", true);
            b.Pomper();
            Assert.Equal(12, b.C.PersonnageChoisi); // le dernier joué, présélectionné
            await b.C.Jouer();
            b.Pomper();
            Assert.True(b.C.EnJeu, b.C.Message);
            Assert.Equal(WindowState.Normal, b.Fenetre.WindowState);
            Assert.Equal("12", b.D.Environnement["ASTRESANG_ENTREE_DIRECTE"]);
            b.D.Fermer();
            for (int i = 0; i < 50 && b.C.EnJeu; i++) { await Task.Delay(20); b.Pomper(); }
        }

        [AvaloniaFact]
        public async Task Options_s_enregistrent_au_clic()
        {
            using var b = new Banc();
            b.F.Repondre("connexion", 200, Ok).Repondre("personnages", 200, Persos);
            await b.C.SeConnecter("lina", "mdp", true);
            b.S.Options.DernierPersonnage = 11;
            b.C.Naviguer(EcranId.Options);
            b.Pomper();
            for (int i = 0; i < 50 && Trouver<TextBlock>(b.Fenetre, "EtatPacks").Text == T.T("options.packsLecture"); i++) { await Task.Delay(10); b.Pomper(); }
            var textes = Textes(b.Fenetre);
            Assert.Contains(T.T("options.dernierPersonnage", "Kaelith"), textes);
            Assert.Contains(T.T("options.packsEtat", T.T("options.packInstalle"), T.T("options.packAbsent")), textes);

            Trouver<ToggleSwitch>(b.Fenetre, "OptionFond").IsChecked = false;
            Trouver<RadioButton>(b.Fenetre, "OptionRester").IsChecked = true;
            Trouver<RadioButton>(b.Fenetre, "OptionHd").IsChecked = true;
            Trouver<ToggleSwitch>(b.Fenetre, "OptionEntreeDirecte").IsChecked = true;
            b.Pomper();
            Assert.False(b.S.Options.FondAnime);
            Assert.Equal(PendantLeJeu.Rester, b.S.Options.PendantJeu);
            Assert.Equal(QualiteDecors.Hd, b.S.Options.Qualite);
            Assert.True(b.S.Options.EntreeDirecte);
            Assert.Equal("1", b.M.Lire("packHd"));
            Assert.False(b.Fenetre.Fond?.Actif ?? false); // fond fixe tout de suite
            Assert.False(b.S.Options.Musique);
            Capture(b.Fenetre, "options");
        }

        [AvaloniaFact]
        public void Fond_animé_bouge_doucement_et_fixe_revient_en_place()
        {
            using var b = new Banc();
            var fond = b.Fenetre.Fond;
            Assert.NotNull(fond);
            Assert.True(fond!.Actif); // option « animé » au départ
            fond.Avancer(10);         // un quart de la période de 40 s
            Assert.InRange(fond.Zoom, 1.02, 1.07);
            b.S.Options.FondAnime = false;
            Assert.False(fond.Actif);
            Assert.Equal(1.0, fond.Zoom);
        }
    }
}
