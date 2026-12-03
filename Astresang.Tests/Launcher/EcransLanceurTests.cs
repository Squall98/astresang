using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Control = Avalonia.Controls.Control;
using Button = Avalonia.Controls.Button;
using TextBox = Avalonia.Controls.TextBox;
using ContentControl = Avalonia.Controls.ContentControl;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Un test par écran du nouveau launcher (étape DL-02), fenêtre dessinée sans écran (Avalonia headless + Skia) :
    /// chaque écran s'ouvre, n'affiche aucune clé manquante, réagit à ses boutons, et laisse une capture dans
    /// <c>capturas-lanzador\dl02-*.png</c> (dossier ignoré par git, recopié dans le dossier de l'étape).
    /// Le serveur est un faux (<see cref="FauxTransport"/>) : aucune requête ne doit partir du fil de l'interface.
    /// </summary>
    public sealed class EcransLanceurTests
    {
        private const string Ok = "{\"etat\":\"ok\",\"jeton\":\"jeton-1\",\"memoriser\":true,\"compte\":{\"id\":3,\"pseudo\":\"Liora\",\"role\":1,\"deuxFa\":false},\"gele\":false,\"messageGel\":\"\",\"emailManquant\":false}";
        private const string Persos = "{\"personajes\":[{\"id\":11,\"nombre\":\"Kaelith\",\"nivel\":200,\"raza\":7,\"sexo\":0,\"aspecto\":\"\"},{\"id\":12,\"nombre\":\"Brindille\",\"nivel\":186,\"raza\":9,\"sexo\":1,\"aspecto\":\"\"}]}";

        private sealed class Banc : IDisposable
        {
            public FauxTransport F { get; } = new FauxTransport().Repondre("etat", 200, "{\"version\":\"3.6.10.10\",\"comptes\":true}");
            public FauxDemarreur D { get; } = new();
            public PreferencesEnMemoire M { get; } = new();
            public FauxJeu? Jeu { get; }
            public ControleurLanceur C { get; }
            public FenetreLanceur Fenetre { get; }

            public Banc(bool avecJeu = true, Astresang.Launcher.Appareil.EmpreinteAppareil? materiel = null, Action<PreferencesEnMemoire>? profil = null)
            {
                profil?.Invoke(M); // ce que le profil gardait avant le démarrage du launcher (DL-10 : comptes mémorisés)
                if (avecJeu) Jeu = new FauxJeu();
                F.FilDeLInterface = Environment.CurrentManagedThreadId;
                var r = ReglagesLanceur.Actuels;
                var client = new ClientLanceur(F, r);
                var chercheur = new ChercheurClient(M, r, () => Jeu?.Dossier ?? "");
                var services = new ServicesLancement { Client = client, Chercheur = chercheur, Demarreur = D, Ecran = () => (1600, 900), DrapeauxPacks = _ => "", EmpreintesTls = () => Array.Empty<string>() };
                C = new ControleurLanceur(client, new SessionLanceur(M, materiel), chercheur, () => EtapesParDefaut.Chaine(services),
                    TextesLanceur.Actuels, r, a => Dispatcher.UIThread.Post(a));
                Fenetre = new FenetreLanceur(C, r, demarrer: false) { Width = 1280, Height = 720 };
                Fenetre.Show();
            }

            public void Pomper() => Dispatcher.UIThread.RunJobs();

            public void Dispose()
            {
                Fenetre.Close();
                Jeu?.Dispose();
            }
        }

        /// <summary>Aucun texte de l'écran ne montre une clé manquante ; renvoie tous les textes visibles.</summary>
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
            // Le rendu headless a une image de retard : une première capture fait passer le changement, la seconde le montre.
            f.CaptureRenderedFrame();
            Dispatcher.UIThread.RunJobs();
            var image = f.CaptureRenderedFrame();
            Assert.NotNull(image);
            image!.Save(Path.Combine(dossier, $"dl02-{nom}.png"));
        }

        private static T Trouver<T>(Control racine, string nom) where T : Control
            => racine.GetLogicalDescendants().OfType<T>().First(c => c.Name == nom);

        // ─── Accueil ────────────────────────────────────────────────────────────────────────

        [AvaloniaFact]
        public async Task Accueil_montre_le_serveur_en_ligne()
        {
            using var b = new Banc();
            Assert.Equal(EcranId.Accueil, b.C.Ecran);
            var avant = Textes(b.Fenetre);
            Assert.Contains(TextesLanceur.Actuels.T("barre.verification"), avant);

            await b.C.SonderServeur();
            b.Pomper();
            var textes = Textes(b.Fenetre);
            Assert.Contains(TextesLanceur.Actuels.T("accueil.enLigne"), textes);
            Assert.Contains(TextesLanceur.Actuels.T("accueil.rappelTitre") + " " + TextesLanceur.Actuels.T("accueil.rappel"), textes);
            Assert.Contains(TextesLanceur.Actuels.T("barre.seConnecter").ToUpperInvariant(), textes);
            Assert.False(b.F.AppeleSurLeFilDeLInterface);
            Capture(b.Fenetre, "accueil");
        }

        [AvaloniaFact]
        public async Task Accueil_serveur_muet_dit_hors_ligne()
        {
            using var b = new Banc();
            var f = new FauxTransport();
            var c = new ControleurLanceur(new ClientLanceur(f), new SessionLanceur(new PreferencesEnMemoire()), new ChercheurClient(new PreferencesEnMemoire(), null, () => ""),
                () => new ChaineLancement(), TextesLanceur.Actuels, ReglagesLanceur.Actuels, a => Dispatcher.UIThread.Post(a));
            var fen = new FenetreLanceur(c, ReglagesLanceur.Actuels, false) { Width = 1280, Height = 720 };
            fen.Show();
            await c.SonderServeur();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(TextesLanceur.Actuels.T("barre.horsLigne"), Textes(fen));
            Capture(fen, "hors-ligne");
            fen.Close();
        }

        // ─── Connexion et code ──────────────────────────────────────────────────────────────

        [AvaloniaFact]
        public async Task Jouer_sans_compte_ouvre_la_connexion_et_refuse_les_champs_vides()
        {
            using var b = new Banc();
            Trouver<Button>(b.Fenetre, "BoutonJouer").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(EcranId.Connexion, b.C.Ecran);
            Assert.IsType<EcranConnexion>(b.Fenetre.EcranCourant);

            var ecran = (EcranConnexion)b.Fenetre.EcranCourant;
            ecran.Envoyer();
            b.Pomper();
            Assert.Equal(TextesLanceur.Actuels.T("connexion.champsVides"), b.C.Message);
            Assert.Equal(0, b.F.Nombre("connexion"));
            Assert.True(Trouver<Button>(b.Fenetre, "BoutonSite").IsEnabled); // « par le site » : branché par DL-10
            Textes(b.Fenetre);
            await Task.CompletedTask;
            Capture(b.Fenetre, "connexion");
        }

        [AvaloniaFact]
        public async Task Mauvais_mot_de_passe_affiche_la_phrase_du_launcher_pas_celle_du_serveur()
        {
            using var b = new Banc();
            b.F.Repondre("connexion", 401, "{\"code\":\"identifiants\",\"message\":\"PHRASE-DU-SERVEUR\"}");
            b.C.Naviguer(EcranId.Jouer);
            b.Pomper();
            var ecran = (EcranConnexion)b.Fenetre.EcranCourant;
            ecran.Remplir("lina", "faux");
            await b.C.SeConnecter("lina", "faux", true);
            b.Pomper();
            var textes = Textes(b.Fenetre);
            Assert.Contains(TextesLanceur.Actuels.T("motifs.identifiants"), textes);
            Assert.DoesNotContain(textes, t => t.Contains("PHRASE-DU-SERVEUR"));
            Assert.False(b.F.AppeleSurLeFilDeLInterface);
            Capture(b.Fenetre, "connexion-refus");
        }

        [AvaloniaFact]
        public async Task Code_par_email_puis_jouer()
        {
            using var b = new Banc();
            b.F.Repondre("connexion", 200, "{\"etat\":\"code-email\",\"defi\":\"defi-1\",\"raison\":\"nouveau-pc\"}")
               .Repondre("connexion/code", 200, Ok)
               .Repondre("personnages", 200, Persos);
            b.C.Naviguer(EcranId.Jouer);
            b.Pomper();
            await b.C.SeConnecter("lina", "mot de passe", true);
            b.Pomper();
            Assert.Equal(EcranId.Code, b.C.Ecran);
            Assert.Contains(TextesLanceur.Actuels.T("code.nouveau-pc"), Textes(b.Fenetre));
            Capture(b.Fenetre, "code");

            await b.C.ValiderCode("123456");
            b.Pomper();
            Assert.Equal(EcranId.Jouer, b.C.Ecran);
            Assert.Equal("Liora", b.C.Compte!.Pseudo);
            Assert.Equal(2, b.C.Personnages.Count);
            Assert.Equal(11, b.C.PersonnageChoisi);
            Assert.Contains("\"defi\":\"defi-1\"", b.F.Demandes.First(d => d.Route == "connexion/code").Corps);

            // Le jeton est gardé chiffré, jamais le mot de passe.
            string garde = b.M.Lire(SessionLanceur.CleJeton);
            Assert.NotEqual("", garde);
            Assert.DoesNotContain("jeton-1", garde);
            Assert.DoesNotContain("mot de passe", garde);

            var textes = Textes(b.Fenetre);
            Assert.Contains("Kaelith", textes);
            Assert.Contains(TextesLanceur.Actuels.T("jouer.niveau", 200), textes);
            Assert.Contains(TextesLanceur.Actuels.T("barre.jouer").ToUpperInvariant(), textes);
            Assert.False(b.F.AppeleSurLeFilDeLInterface);
            Capture(b.Fenetre, "jouer");
        }

        [AvaloniaFact]
        public async Task Double_verification_demande_le_code_de_l_application()
        {
            using var b = new Banc();
            b.F.Repondre("connexion", 200, "{\"etat\":\"2fa\",\"defi\":\"defi-2\"}");
            await b.C.SeConnecter("lina", "mdp", true);
            b.Pomper();
            Assert.Equal(EcranId.Code, b.C.Ecran);
            Assert.Contains(TextesLanceur.Actuels.T("code.deuxFa"), Textes(b.Fenetre));
            Trouver<Button>(b.Fenetre, "BoutonRetourCode").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(EcranId.Connexion, b.C.Ecran);
        }

        [AvaloniaFact]
        public async Task Connexion_reprise_au_demarrage_avec_le_jeton_mémorisé()
        {
            using var b = new Banc();
            new SessionLanceur(b.M).Memoriser("jeton-1");
            b.F.Repondre("reprendre", 200, Ok).Repondre("personnages", 200, Persos);
            await b.C.Reprendre();
            b.Pomper();
            Assert.Equal("Liora", b.C.Compte?.Pseudo);
            Assert.Contains("\"jeton\":\"jeton-1\"", b.F.Demandes.First(d => d.Route == "reprendre").Corps);

            // Un jeton refusé (autre PC, périmé) est oublié.
            using var b2 = new Banc();
            new SessionLanceur(b2.M).Memoriser("vieux");
            b2.F.Repondre("reprendre", 401, "{\"code\":\"session\",\"message\":\"x\"}");
            await b2.C.Reprendre();
            b2.Pomper();
            Assert.Null(b2.C.Compte);
            Assert.Equal("", new SessionLanceur(b2.M).JetonMemorise);
        }

        // ─── Jouer : lancement ──────────────────────────────────────────────────────────────

        private static async Task Connecter(Banc b)
        {
            b.F.Repondre("connexion", 200, Ok).Repondre("personnages", 200, Persos);
            await b.C.SeConnecter("lina", "mdp", true);
            b.Pomper();
        }

        [AvaloniaFact]
        public async Task Jouer_lance_le_jeu_puis_rend_le_compte_à_la_fermeture()
        {
            using var b = new Banc();
            b.F.Repondre("ticket", 200, "{\"instancia\":9,\"hash\":\"" + new string('b', 64) + "\",\"expireDans\":60,\"compte\":3,\"role\":1}")
               .Repondre("fin", 200, "{\"bien\":true}");
            await Connecter(b);

            await b.C.Jouer();
            b.Pomper();
            Assert.True(b.C.EnJeu);
            Assert.Equal(1, b.D.Demarrages);
            Assert.Equal(b.Jeu!.Exe, b.D.Exe);
            Assert.False(Trouver<Button>(b.Fenetre, "BoutonJouer").IsEnabled); // pas de deuxième jeu par un double clic
            Assert.Contains(TextesLanceur.Actuels.T("lancement.reussi"), Textes(b.Fenetre));
            Capture(b.Fenetre, "en-jeu");

            b.D.Fermer();
            for (int i = 0; i < 50 && b.C.EnJeu; i++) { await Task.Delay(20); b.Pomper(); }
            Assert.False(b.C.EnJeu);
            Assert.Equal(1, b.F.Nombre("fin"));
            Assert.True(Trouver<Button>(b.Fenetre, "BoutonJouer").IsEnabled);
            Assert.False(b.F.AppeleSurLeFilDeLInterface);
        }

        [AvaloniaFact]
        public async Task Jouer_refusé_affiche_le_motif()
        {
            using var b = new Banc();
            b.F.Repondre("ticket", 409, "{\"code\":\"cuenta-ya-abierta\",\"message\":\"x\"}");
            await Connecter(b);
            await b.C.Jouer();
            b.Pomper();
            Assert.False(b.C.EnJeu);
            Assert.Equal(0, b.D.Demarrages);
            Assert.Contains(TextesLanceur.Actuels.T("lancement.echec", TextesLanceur.Actuels.T("motifs.cuenta-ya-abierta")), Textes(b.Fenetre));
            Capture(b.Fenetre, "refus");
        }

        // ─── Installation et options ────────────────────────────────────────────────────────

        [AvaloniaFact]
        public async Task Jeu_introuvable_ouvre_l_installation_puis_le_choix_le_règle()
        {
            using var b = new Banc(avecJeu: false);
            await Connecter(b);
            await b.C.Jouer();
            b.Pomper();
            Assert.Equal(EcranId.Installation, b.C.Ecran);
            Assert.Equal(0, b.F.Nombre("ticket"));
            var textes = Textes(b.Fenetre);
            Assert.Contains(TextesLanceur.Actuels.T("installation.titre").ToUpperInvariant(), textes);
            Capture(b.Fenetre, "installation");

            using var jeu = new FauxJeu();
            b.Fenetre.Choisir = () => Task.FromResult<string?>(jeu.Exe);
            Trouver<Button>(b.Fenetre, "BoutonChoisirJeuInstallation").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 20 && b.C.Ecran == EcranId.Installation; i++) { await Task.Delay(10); b.Pomper(); }
            Assert.Equal(EcranId.Jouer, b.C.Ecran);
            Assert.True(b.C.Recherche.Trouve);
            Assert.Equal(jeu.Exe, b.M.Lire(ChercheurClient.CleChoix));
        }

        [AvaloniaFact]
        public void Options_montre_ou_est_le_jeu()
        {
            using var b = new Banc();
            Trouver<Button>(b.Fenetre, "NavOptions").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(EcranId.Options, b.C.Ecran);
            Assert.Contains(EcranBase.CheminLisible(b.Jeu!.Exe), Textes(b.Fenetre));
            Assert.DoesNotContain(Textes(b.Fenetre), s => s.Contains(Environment.UserName + "\\", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("actif", Trouver<Button>(b.Fenetre, "NavOptions").Classes);
            Capture(b.Fenetre, "options");
        }

        [AvaloniaFact]
        public void Options_montre_le_code_d_appareil_et_le_bouton_pour_le_copier()
        {
            // DL-09 : le code d'appareil du PC (ici un faux PC), et « Copier mon code d'appareil » pour déclarer un foyer.
            var materiel = new Astresang.Launcher.Appareil.EmpreinteAppareil(new SourceFixe(EmpreinteAppareilTests.Portable()),
                Astresang.Launcher.Appareil.ReglagesAppareil.Charger(Path.GetTempPath()));
            using var b = new Banc(materiel: materiel);
            Trouver<Button>(b.Fenetre, "NavOptions").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            string code = b.C.CodeAppareil;
            Assert.Matches("^.{4}-.{4}-.{4}$", code);
            Assert.Equal(code, Trouver<TextBlock>(b.Fenetre, "CodeAppareil").Text);
            var textes = Textes(b.Fenetre);
            Assert.Contains(TextesLanceur.Actuels.T("appareil.titre").ToUpperInvariant(), textes);
            Assert.Contains(TextesLanceur.Actuels.T("appareil.copier"), textes);

            Trouver<Button>(b.Fenetre, "BoutonCopierCodeAppareil").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            // La copie est asynchrone (presse-papiers) : la phrase arrive un peu après le clic.
            string apres = "";
            for (int i = 0; i < 300 && apres.Length == 0; i++)
            {
                b.Pomper();
                apres = Trouver<TextBlock>(b.Fenetre, "CodeAppareilCopie").Text ?? "";
                if (apres.Length == 0) System.Threading.Thread.Sleep(10);
            }
            Assert.True(apres == TextesLanceur.Actuels.T("appareil.copie") || apres == TextesLanceur.Actuels.T("appareil.copieImpossible"), apres);
            Capture(b.Fenetre, "options-code-appareil");
        }

        [AvaloniaFact]
        public void Options_sans_materiel_lisible_le_dit()
        {
            using var b = new Banc();
            Trouver<Button>(b.Fenetre, "NavOptions").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(TextesLanceur.Actuels.T("appareil.indisponible"), Trouver<TextBlock>(b.Fenetre, "CodeAppareil").Text);
            Trouver<Button>(b.Fenetre, "BoutonCopierCodeAppareil").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(TextesLanceur.Actuels.T("appareil.indisponible"), Trouver<TextBlock>(b.Fenetre, "CodeAppareilCopie").Text);
        }

        [AvaloniaFact]
        public void Chaque_écran_s_ouvre_sans_clé_manquante()
        {
            using var b = new Banc();
            foreach (EcranId id in Enum.GetValues<EcranId>())
            {
                var e = b.Fenetre.EcranDe(id);
                e.Actualiser();
                Textes(e);
            }
            Assert.Empty(TextesLanceur.Actuels.Demandees.Where(k => !TextesLanceur.Actuels.A(k)
                && !k.StartsWith("motifs.", StringComparison.Ordinal)));
        }

        // ─── DL-10 : comptes sur ce PC, renvoi au site, adresse et empreinte du serveur ─────

        private static void CaptureDl10(FenetreLanceur f, string nom)
        {
            Dispatcher.UIThread.RunJobs();
            string dossier = Path.Combine(SocleLanceurTests.RacineDeLaSolution(), "capturas-lanzador");
            Directory.CreateDirectory(dossier);
            f.CaptureRenderedFrame();
            Dispatcher.UIThread.RunJobs();
            var image = f.CaptureRenderedFrame();
            Assert.NotNull(image);
            image!.Save(Path.Combine(dossier, $"dl10-{nom}.png"));
        }

        [AvaloniaFact]
        public async Task Connexion_montre_les_comptes_sur_ce_pc_un_clic_pour_entrer_et_le_renvoi_au_site()
        {
            using var b = new Banc(profil: m =>
            {
                var comptes = new Astresang.Launcher.UI.Compte.ComptesMemorises(m);
                comptes.Garder(4, "Brindille", "jeton-brindille");
                comptes.Garder(3, "Liora", "jeton-1");
            });
            b.F.Repondre("connexion", 401, "{\"code\":\"identifiants\",\"message\":\"x\"}");
            Trouver<Button>(b.Fenetre, "BoutonJouer").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            var ecran = (EcranConnexion)b.Fenetre.EcranCourant;
            Assert.Equal("Liora", Trouver<Button>(b.Fenetre, "CompteMemorise3").Content);
            Assert.Equal("Brindille", Trouver<Button>(b.Fenetre, "CompteMemorise4").Content);
            Assert.True(Trouver<Button>(b.Fenetre, "OublierCompte4").IsVisible);

            // Trois mots de passe refusés : la phrase du renvoi au site.
            for (int i = 0; i < 3; i++)
            {
                ecran.Remplir("liora", "faux");
                ecran.Envoyer();
                for (int k = 0; k < 50 && b.F.Nombre("connexion") < i + 1; k++) { await Task.Delay(10); b.Pomper(); }
                await Task.Delay(30);
                b.Pomper();
            }
            Assert.Equal(TextesLanceur.Actuels.T("connexion.renvoiSite", 3), Trouver<TextBlock>(b.Fenetre, "MessageConnexion").Text);
            Assert.True(Trouver<Button>(b.Fenetre, "BoutonSite").IsEnabled);
            Textes(b.Fenetre);
            CaptureDl10(b.Fenetre, "connexion-comptes-et-renvoi");

            // Un clic sur Liora : entrée sans mot de passe, avec son jeton.
            b.F.Repondre("reprendre", 200, Ok).Repondre("personnages", 200, Persos);
            Trouver<Button>(b.Fenetre, "CompteMemorise3").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int k = 0; k < 100 && b.C.Ecran != EcranId.Jouer; k++) { await Task.Delay(10); b.Pomper(); }
            Assert.Equal(EcranId.Jouer, b.C.Ecran);
            Assert.Contains("jeton-1", b.F.Demandes.Last(d => d.Route == "reprendre").Corps);
        }

        [AvaloniaFact]
        public void Options_montre_l_adresse_du_serveur_et_son_empreinte_a_cote()
        {
            using var b = new Banc();
            Trouver<Button>(b.Fenetre, "NavOptions").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Trouver<TextBox>(b.Fenetre, "ChampAdresseServeur").Text = "jeu.example";
            Trouver<TextBox>(b.Fenetre, "ChampEmpreinte").Text = "pas-une-empreinte";
            Trouver<Button>(b.Fenetre, "BoutonEnregistrerServeur").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(TextesLanceur.Actuels.T("options.empreinteInvalide", "pas-une-empreinte"), b.C.Message);
            Assert.True(b.C.MessageEstErreur);
            Assert.Equal("", b.M.Lire("empreintesTls"));

            string empreinte = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(i * 7)).ToArray());
            Trouver<TextBox>(b.Fenetre, "ChampEmpreinte").Text = empreinte;
            Trouver<Button>(b.Fenetre, "BoutonEnregistrerServeur").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            b.Pomper();
            Assert.Equal(TextesLanceur.Actuels.T("options.serveurEnregistre"), b.C.Message);
            Assert.Equal("jeu.example", b.M.Lire("servidor"));
            Assert.Equal(empreinte, b.M.Lire("empreintesTls"));
            Textes(b.Fenetre);
            CaptureDl10(b.Fenetre, "options-adresse-et-empreinte");
        }
    }
}
