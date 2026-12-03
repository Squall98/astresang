using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Astresang.Launcher;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Xunit;
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using ProgressBar = Avalonia.Controls.ProgressBar;
using TextBlock = Avalonia.Controls.TextBlock;
using Border = Avalonia.Controls.Border;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Étape DL-18 : les restes de la recette DL-17 (<c>developpement\DL-17-…\essais\defauts.md</c>) :
    /// n° 3 progression du téléchargement dans la barre du bas, n° 5 « Jeu … · Launcher … », n° 8 réglages illisibles dits
    /// au joueur, n° 9 « Le jeu ne se lance pas ? » encadré, n° 10 version du mod prise du paquet publié. La fenêtre est
    /// dessinée sans écran (Avalonia headless) : captures dans <c>capturas-lanzador\dl18-*.png</c> (ignoré par git).
    /// </summary>
    public sealed class RestesRecetteTests
    {
        private const string Ok = "{\"etat\":\"ok\",\"jeton\":\"jeton-1\",\"memoriser\":true,\"compte\":{\"id\":3,\"pseudo\":\"Liora\",\"role\":1,\"deuxFa\":false},\"gele\":false,\"messageGel\":\"\",\"emailManquant\":false}";
        private const string Persos = "{\"personajes\":[{\"id\":11,\"nombre\":\"Kaelith\",\"nivel\":200,\"raza\":7,\"sexo\":0,\"aspecto\":\"\"}]}";

        /// <summary>Une étape qui dit sa progression puis attend qu'on la libère (le téléchargement du jeu, en faux).</summary>
        private sealed class EtapeLongue : IEtapeLancement
        {
            public TaskCompletionSource Liberer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Dit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public string Nom => BranchementsLanceur.PremierTelechargement;

            public async Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
            {
                var suivi = new Astresang.Launcher.UI.Installation.SuiviMiseAJour();
                var p = new ProgresAvancement(c.Avancement!, suivi, TimeSpan.Zero);
                const long total = 13L * 1024 * 1024 * 1024;
                p.Report(new ProgresDistribution(PhaseDistribution.Telechargement, total / 4, total));
                Dit.SetResult();
                await Liberer.Task.WaitAsync(annuler);
                return ResultatEtape.Refus("mise-a-jour-en-panne"); // la suite n'a rien à faire ici : on s'arrête là
            }
        }

        private sealed class Banc : IDisposable
        {
            public FauxTransport F { get; } = new FauxTransport().Repondre("etat", 200, "{\"version\":\"3.6.10.10\",\"comptes\":true}");
            public PreferencesEnMemoire M { get; } = new();
            public FauxJeu Jeu { get; } = new();
            public ControleurLanceur C { get; }
            public FenetreLanceur Fenetre { get; }

            public Banc(Func<ChaineLancement>? chaine = null, IReadOnlyList<string>? illisibles = null, int hauteur = 720)
            {
                F.FilDeLInterface = Environment.CurrentManagedThreadId;
                var r = ReglagesLanceur.Actuels;
                var client = new ClientLanceur(F, r);
                var chercheur = new ChercheurClient(M, r, () => Jeu.Dossier);
                var services = new ServicesLancement { Client = client, Chercheur = chercheur, Demarreur = new FauxDemarreur(), Ecran = () => (1600, 900), DrapeauxPacks = _ => "", EmpreintesTls = () => Array.Empty<string>() };
                C = new ControleurLanceur(client, new SessionLanceur(M), chercheur, chaine ?? (() => EtapesParDefaut.Chaine(services)),
                    TextesLanceur.Actuels, r, a => Dispatcher.UIThread.Post(a),
                    fichiersIllisibles: () => illisibles ?? Array.Empty<string>());
                Fenetre = new FenetreLanceur(C, r, demarrer: false) { Width = 1280, Height = hauteur };
                Fenetre.Show();
            }

            public void Pomper() => Dispatcher.UIThread.RunJobs();

            public async Task Connecter()
            {
                F.Repondre("connexion", 200, Ok).Repondre("personnages", 200, Persos);
                await C.SeConnecter("liora", "mdp", true);
                Pomper();
            }

            public void Dispose()
            {
                Fenetre.Close();
                Jeu.Dispose();
            }
        }

        private static T Trouver<T>(Control racine, string nom) where T : Control
            => racine.GetLogicalDescendants().OfType<T>().First(c => c.Name == nom);

        private static void Capture(FenetreLanceur f, string nom)
        {
            Dispatcher.UIThread.RunJobs();
            string dossier = Path.Combine(SocleLanceurTests.RacineDeLaSolution(), "capturas-lanzador");
            Directory.CreateDirectory(dossier);
            f.CaptureRenderedFrame();
            Dispatcher.UIThread.RunJobs();
            var image = f.CaptureRenderedFrame();
            Assert.NotNull(image);
            image!.Save(Path.Combine(dossier, $"dl18-{nom}.png"));
        }

        // ─── n° 3 : la progression du téléchargement ────────────────────────────────────────

        [Fact]
        public void La_progression_n_est_redite_qu_une_fois_par_intervalle_sauf_changement_de_phase()
        {
            long horloge = 1000;
            var dits = new List<(string Phrase, double? Fraction)>();
            var p = new ProgresAvancement((s, f) => dits.Add((s, f)), new Astresang.Launcher.UI.Installation.SuiviMiseAJour(), TimeSpan.FromMilliseconds(250), () => horloge);

            p.Report(new ProgresDistribution(PhaseDistribution.Liste, 0, 0));
            p.Report(new ProgresDistribution(PhaseDistribution.Telechargement, 0, 1000));      // autre phase : dit
            for (int i = 1; i <= 50; i++) p.Report(new ProgresDistribution(PhaseDistribution.Telechargement, i, 1000)); // trop tôt : tus
            horloge += 250;
            p.Report(new ProgresDistribution(PhaseDistribution.Telechargement, 500, 1000));    // l'intervalle est passé : dit
            p.Report(new ProgresDistribution(PhaseDistribution.Fini, 1, 1));                   // la fin : toujours dite

            Assert.Equal(4, dits.Count);
            Assert.Null(dits[0].Fraction);                       // « Recherche des mises à jour… » : barre sans chiffre
            Assert.Equal(0, dits[1].Fraction);
            Assert.Equal(0.5, dits[2].Fraction);
            Assert.Contains("50 %", dits[2].Phrase);
            Assert.Equal(1, dits[3].Fraction);
            Assert.All(dits, d => Assert.DoesNotContain(TextesLanceur.MarqueManquant, d.Phrase));
        }

        [Fact]
        public async Task Le_premier_telechargement_donne_le_contexte_a_celui_qui_telecharge()
        {
            // Le chemin réel : EtapePremierTelechargement passe le contexte (et donc sa progression) au téléchargement.
            string dossier = Path.Combine(Path.GetTempPath(), "dl18-installe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            try
            {
                new RepereInstallation().Ecrire(dossier, ReglagesInstallation.Charger(dossier));
                Assert.True(PointEntree.EstInstalle(dossier));
                ContexteLancement? recu = null;
                var etape = new EtapePremierTelechargement(dossier, (_, c, _) => { recu = c; return Task.FromResult(new IssueMiseAJour(IssuesMiseAJour.NonConfiguree)); });
                var contexte = new ContexteLancement { Avancement = (_, _) => { } };
                var r = await etape.Executer(contexte, CancellationToken.None);
                Assert.True(r.Ok);
                Assert.Same(contexte, recu);
                Assert.NotNull(BranchementsLanceur.ProgresPour(contexte, dossier));
                Assert.Null(BranchementsLanceur.ProgresPour(new ContexteLancement(), dossier));
            }
            finally { Directory.Delete(dossier, true); }
        }

        [AvaloniaFact]
        public async Task La_barre_du_bas_montre_la_progression_du_telechargement_du_jeu()
        {
            var longue = new EtapeLongue();
            using var b = new Banc(() => new ChaineLancement().Ajouter(longue));
            await b.Connecter();
            var progression = Trouver<ProgressBar>(b.Fenetre, "BarreProgression");
            Assert.False(progression.IsVisible);

            var jouer = b.C.Jouer();
            await longue.Dit.Task.WaitAsync(TimeSpan.FromSeconds(10));
            for (int k = 0; k < 50 && !b.C.AvancementEnCours; k++) { await Task.Delay(10); b.Pomper(); }

            Assert.True(b.C.AvancementEnCours);
            Assert.True(progression.IsVisible);
            Assert.False(progression.IsIndeterminate);
            Assert.Equal(0.25, progression.Value, 3);
            string message = Trouver<TextBlock>(b.Fenetre, "BarreMessage").Text ?? "";
            Assert.Contains("(25 %)", message);
            Assert.Contains("13", message);
            Assert.False(Trouver<Button>(b.Fenetre, "BoutonJouer").IsEnabled);
            Capture(b.Fenetre, "progression-telechargement");

            longue.Liberer.SetResult();
            await jouer;
            b.Pomper();
            Assert.False(b.C.AvancementEnCours);
            Assert.False(progression.IsVisible);
        }

        // ─── n° 5 : la barre du bas nomme les deux versions ─────────────────────────────────

        [AvaloniaFact]
        public void La_barre_du_bas_dit_la_version_du_jeu_et_celle_du_launcher()
        {
            using var b = new Banc();
            b.Pomper();
            string texte = Trouver<TextBlock>(b.Fenetre, "BarreVersion").Text ?? "";
            Assert.Equal(TextesLanceur.Actuels.T("barre.version", Contract.Version, VersionMinimale.DuLauncher()), texte);
            Assert.Contains(Contract.Version, texte);
            Assert.Contains(VersionMinimale.DuLauncher(), texte);
            Assert.NotEqual(Contract.Version, VersionMinimale.DuLauncher());
            Capture(b.Fenetre, "barre-du-bas-versions");
        }

        // ─── n° 8 : un réglage illisible se dit au joueur ───────────────────────────────────

        [Fact]
        public void Un_reglage_illisible_a_cote_est_note_puis_oublie_une_fois_reparé()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "dl18-illisible-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            string chemin = Path.Combine(dossier, ReglagesDistribution.Fichier);
            try
            {
                var vus = new List<string>();
                void Vu(string c) { lock (vus) vus.Add(c); }
                FichierJson.Illisible += Vu;
                try
                {
                    File.WriteAllText(chemin, "{ \"telechargement\": { \"paralleles\": 2, } \"oups\" }");
                    var r = ReglagesDistribution.Charger(dossier);
                    Assert.Equal(4, r.Paralleles); // valeurs embarquées gardées
                    Assert.Contains(chemin, FichierJson.Illisibles);
                    lock (vus) Assert.Contains(chemin, vus);

                    File.WriteAllText(chemin, "{ \"telechargement\": { \"paralleles\": 2 } }");
                    Assert.Equal(2, ReglagesDistribution.Charger(dossier).Paralleles);
                    Assert.DoesNotContain(chemin, FichierJson.Illisibles);
                }
                finally { FichierJson.Illisible -= Vu; }
            }
            finally { Directory.Delete(dossier, true); }
        }

        [AvaloniaFact]
        public async Task Un_reglage_illisible_se_dit_dans_la_barre_du_bas()
        {
            string chemin = Path.Combine(Path.GetTempPath(), "Astresang", ReglagesDistribution.Fichier);
            using var b = new Banc(illisibles: new[] { chemin });
            await b.Connecter();
            b.C.Naviguer(EcranId.Accueil);
            b.Pomper();
            var message = Trouver<TextBlock>(b.Fenetre, "BarreMessage");
            Assert.Equal(TextesLanceur.Actuels.T("barre.reglageIllisible", ReglagesDistribution.Fichier), message.Text);
            Assert.DoesNotContain(Path.GetTempPath(), message.Text); // le nom seul, jamais le dossier du profil
            Assert.True(message.Classes.Contains("erreur"));
            Capture(b.Fenetre, "reglage-illisible");
        }

        [Fact]
        public void Tous_les_json_embarques_se_lisent()
        {
            // DL-18 : distribution.json embarqué avait une barre oblique non doublée et se lisait vide, sans rien dire.
            var asm = typeof(FichierJson).Assembly;
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            var noms = asm.GetManifestResourceNames().Where(n => n.StartsWith(FichierJson.PrefixeRessource, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)).ToList();
            Assert.Contains(FichierJson.PrefixeRessource + ReglagesDistribution.Fichier, noms);
            foreach (string nom in noms)
            {
                using var flux = asm.GetManifestResourceStream(nom)!;
                var ex = Record.Exception(() => JsonDocument.Parse(flux, options).Dispose());
                Assert.True(ex == null, $"{nom} : {ex?.Message}");
            }
            var embarque = FichierJson.Embarque(ReglagesDistribution.Fichier);
            Assert.Equal("ASTRESANG_VERSIONS_PAQUETS", FichierJson.Lire(embarque, "jeu.variable_versions")?.GetValue<string>());
        }

        // ─── n° 9 : « Le jeu ne se lance pas ? » encadré comme les autres panneaux ──────────

        [AvaloniaFact]
        public void Le_panneau_le_jeu_ne_se_lance_pas_est_encadre_comme_les_autres()
        {
            using var b = new Banc(hauteur: 1500);
            b.C.Naviguer(EcranId.Options);
            b.Pomper();
            var cadre = Trouver<Border>(b.Fenetre, "PanneauSignalerLancement");
            var modele = Trouver<Border>(b.Fenetre, "PanneauAPropos");
            Assert.Equal(modele.Background, cadre.Background);
            Assert.Equal(modele.BorderBrush, cadre.BorderBrush);
            Assert.Equal(modele.CornerRadius, cadre.CornerRadius);
            Assert.Equal(modele.Padding, cadre.Padding);

            var signaler = cadre.GetLogicalDescendants().OfType<Astresang.Launcher.Rapports.PanneauSignaler>().Single();
            var titres = cadre.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("titre-panneau")).ToList();
            Assert.Single(titres); // un seul titre : celui du cadre, en capitales comme les autres
            Assert.Equal(signaler.Titre.ToUpperInvariant(), titres[0].Text);
            Assert.Contains(cadre.GetLogicalDescendants().OfType<Button>(), x => x.Name == "BoutonSignaler");
            Capture(b.Fenetre, "options-le-jeu-ne-se-lance-pas");
        }

        // ─── n° 10 : la version du mod prise du paquet publié ───────────────────────────────

        [Fact]
        public void Les_versions_des_paquets_poses_sont_donnees_au_jeu()
        {
            string racine = Path.Combine(Path.GetTempPath(), "dl18-versions-" + Guid.NewGuid().ToString("N"));
            string jeu = Path.Combine(racine, "jeu");
            string etat = Path.Combine(racine, "etat");
            Directory.CreateDirectory(jeu);
            try
            {
                var reglages = ReglagesDistribution.Charger(racine);
                var c = new ContexteLancement { CheminClient = Path.Combine(jeu, "Dofus.exe") };

                // Jamais mis à jour : rien de connu, rien posé (le mod dira la version de sa DLL).
                BranchementsLanceur.PoserVersions(c, reglages, etat);
                Assert.False(c.Environnement.ContainsKey(reglages.VariableVersions));

                var e = new EtatInstallation { Racine = jeu };
                e.Paquets["mod"] = "1.5.0";
                e.Paquets["client"] = "3.6.10.11";
                e.Paquets["chargeur"] = "0.7.3+6.0.36";
                e.Sauver(etat);
                BranchementsLanceur.PoserVersions(c, reglages, etat);
                string valeur = c.Environnement[reglages.VariableVersions];
                Assert.Equal("chargeur=0.7.3+6.0.36;client=3.6.10.11;mod=1.5.0", valeur);

                // Ce que le mod en lit (même code que AstresangFix\Astresang\VersionPaquet.cs).
                Assert.Equal(AstresangFix.Astresang.VersionPaquet.Variable, reglages.VariableVersions);
                Assert.Equal("1.5.0 (paquet publié)", AstresangFix.Astresang.VersionPaquet.Texte(valeur, "1.4.0"));
            }
            finally { Directory.Delete(racine, true); }
        }

        [Theory]
        [InlineData(null, "1.4.0 (DLL)")]
        [InlineData("", "1.4.0 (DLL)")]
        [InlineData("client=3.6.10.11", "1.4.0 (DLL)")]
        [InlineData("mod=1.5.0", "1.5.0 (paquet publié)")]
        [InlineData(" mod = 2.0.0-essai ;client=3", "2.0.0-essai (paquet publié)")]
        [InlineData("mod=<b>gras</b>", "1.4.0 (DLL)")]
        [InlineData("modules=9;mod=", "1.4.0 (DLL)")]
        public void Le_mod_lit_sa_version_dans_celles_des_paquets(string? brut, string attendu)
            => Assert.Equal(attendu, AstresangFix.Astresang.VersionPaquet.Texte(brut!, "1.4.0"));
    }
}
