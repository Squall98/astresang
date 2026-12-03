using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Accueil;
using Astresang.Launcher.UI.Options;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// La fenêtre du nouveau launcher (étape DL-02), d'après le look A « L'Affiche » de la maquette DL-01 :
    /// l'illustration en fond, le logo et le menu en haut (Accueil, Jouer, Options, liens), l'écran au milieu,
    /// la barre du bas (état du serveur, message, version, aide, gros bouton « Jouer »). Aucun texte écrit ici :
    /// tout vient de <c>textes.fr.json</c> par clé ; réglages et couleurs de <c>reglages-lanceur.json</c>.
    /// </summary>
    public sealed class FenetreLanceur : Window
    {
        private readonly ControleurLanceur _c;
        private readonly Theme _th;
        private readonly TextesLanceur _t;
        private readonly Dictionary<EcranId, EcranBase> _ecrans = new();
        private readonly ContentControl _contenu;
        private readonly Dictionary<EcranId, Button> _onglets = new();
        private readonly Border _pastille;
        private readonly TextBlock _etatServeur;
        private readonly TextBlock _message;
        private readonly TextBlock _version;
        private readonly ProgressBar _progression;
        private readonly Button _jouer;
        private readonly ServicesAccueil _accueil;
        private readonly FondAnime? _fondAnime;
        private readonly ComportementFenetre _comportement;
        private readonly ReglagesLanceur _reglagesLiens;
        private readonly Dictionary<string, Button> _boutonsLiens = new();

        /// <summary>La fenêtre réelle : vrai réseau, vrai profil, vrai démarrage du jeu.</summary>
        public FenetreLanceur() : this(Assembler(null, null), ReglagesLanceur.Actuels, demarrer: true, Reels) { }

        /// <summary>Les services réels de l'accueil et des options (DL-07), partagés avec la chaîne de lancement.</summary>
        private static ServicesAccueil Reels => _reels ??= ServicesAccueil.Reels(ReglagesLanceur.Actuels);
        private static ServicesAccueil? _reels;

        /// <summary>Pour les tests : avec le contrôleur donné (faux transport, préférences en mémoire).</summary>
        public FenetreLanceur(ControleurLanceur controleur, ReglagesLanceur reglages, bool demarrer, ServicesAccueil? accueil = null)
        {
            _c = controleur;
            // Accueil et options (DL-07) : sans services donnés, un faux silencieux (aucun appel, options en mémoire).
            _accueil = accueil ?? new ServicesAccueil
            {
                Source = new SourceAccueil(new TransportMuet(), new SiteMuet(), reglages, a => Dispatcher.UIThread.Post(a)),
                Options = new OptionsJoueur(new PreferencesEnMemoire(), reglages),
                Musique = new MusiqueLanceur(reglages),
                Ouvrir = _ => { },
            };
            _t = controleur.Textes;
            _th = new Theme(reglages);
            Styles.Add(_th.Styles());

            Title = _t.T("fenetre.titre");
            Width = reglages.Largeur;
            Height = reglages.Hauteur;
            MinWidth = reglages.LargeurMin;
            MinHeight = reglages.HauteurMin;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = _th.Ombre;
            FontFamily = _th.PoliceTexte;

            // ─── Le haut : logo, menu, liens ───────────────────────────────────────────────
            var logo = new TextBlock
            {
                Name = "Logo", Text = _t.T("fenetre.titre").ToUpperInvariant(), FontFamily = _th.PoliceTitre, FontSize = 26,
                FontWeight = FontWeight.Bold, Foreground = _th.Or, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 28, 0),
            };
            var menu = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            menu.Children.Add(logo);
            foreach (var (id, cle) in new[] { (EcranId.Accueil, "nav.accueil"), (EcranId.Jouer, "nav.jouer"), (EcranId.Options, "nav.options") })
            {
                var b = new Button { Name = "Nav" + id, Content = _t.T(cle).ToUpperInvariant(), Classes = { "onglet" }, FontFamily = _th.PoliceTitre, VerticalAlignment = VerticalAlignment.Center };
                var cible = id;
                b.Click += (_, _) => _c.Naviguer(cible);
                _onglets[id] = b;
                menu.Children.Add(b);
            }
            var liens = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            _reglagesLiens = reglages;
            foreach (string nom in new[] { "site", "voter", "discord", "streams" })
            {
                // D1b-224 (L1) : l'adresse est relue à chaque fois (réglage, serveur, site local) ; pas d'adresse : bouton caché.
                var b = new Button { Name = "Lien" + nom, Content = _t.T("nav." + nom), Classes = { "secondaire" } };
                string n = nom;
                b.Click += (_, _) => _accueil.Ouvrir(_reglagesLiens.Lien(n));
                b.IsVisible = UI.Accueil.SourceAccueil.LienSur(reglages.Lien(nom));
                _boutonsLiens[nom] = b;
                liens.Children.Add(b);
            }
            var haut = new DockPanel { Margin = new Thickness(28, 16, 28, 8) };
            DockPanel.SetDock(liens, Dock.Right);
            haut.Children.Add(liens);
            haut.Children.Add(menu);

            // ─── Le milieu : l'écran en cours ──────────────────────────────────────────────
            _contenu = new ContentControl { Name = "Contenu", Margin = new Thickness(28, 12, 28, 12) };

            // ─── Le bas : état, message, version, aide, Jouer ──────────────────────────────
            _pastille = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
            _etatServeur = new TextBlock { Name = "BarreEtat", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var etat = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Width = 180 };
            etat.Children.Add(_pastille);
            etat.Children.Add(_etatServeur);
            _message = new TextBlock { Name = "BarreMessage", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
            // DL-18 (défaut n° 3 de la recette DL-17) : la progression du téléchargement du jeu, sous la phrase.
            _progression = new ProgressBar
            {
                Name = "BarreProgression", Minimum = 0, Maximum = 1, Height = 6, MinHeight = 6, MaxWidth = 460,
                HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0), IsVisible = false,
                Foreground = _th.Or,
            };
            var milieuBas = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            milieuBas.Children.Add(_message);
            milieuBas.Children.Add(_progression);
            _version = new TextBlock { Name = "BarreVersion", Classes = { "doux" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
            var aide = new Button { Name = "BoutonAide", Content = _t.T("barre.aide"), Classes = { "lien" }, VerticalAlignment = VerticalAlignment.Center };
            aide.Click += (_, _) => _c.Naviguer(_c.Recherche.Trouve ? EcranId.Options : EcranId.Installation);
            _jouer = new Button { Name = "BoutonJouer", Classes = { "primaire", "jouer" }, VerticalAlignment = VerticalAlignment.Center };
            _jouer.Click += (_, _) => _ = _c.Jouer();

            var droiteBas = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            droiteBas.Children.Add(_version);
            droiteBas.Children.Add(aide);
            droiteBas.Children.Add(new Border { Width = 18 });
            droiteBas.Children.Add(_jouer);
            var bas = new DockPanel { Margin = new Thickness(28, 8, 28, 18) };
            DockPanel.SetDock(etat, Dock.Left);
            DockPanel.SetDock(droiteBas, Dock.Right);
            bas.Children.Add(etat);
            bas.Children.Add(droiteBas);
            bas.Children.Add(milieuBas);

            var grille = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
            Grid.SetRow(haut, 0);
            Grid.SetRow(_contenu, 1);
            Grid.SetRow(bas, 2);
            grille.Children.Add(haut);
            grille.Children.Add(_contenu);
            grille.Children.Add(bas);

            // ─── Le fond : l'illustration, assombrie vers les bords ────────────────────────
            var fond = new Panel();
            var image = ImageDeFond(reglages.ImageDeFond);
            if (image != null)
            {
                var vue = new Image { Name = "Fond", Source = image, Stretch = Stretch.UniformToFill };
                fond.ClipToBounds = true;
                fond.Children.Add(vue);
                _fondAnime = new FondAnime(vue, reglages);
            }
            fond.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0xB0, 0x0A, 0x03, 0x03), 0),
                        new GradientStop(Color.FromArgb(0x30, 0x0A, 0x03, 0x03), 0.35),
                        new GradientStop(Color.FromArgb(0xE0, 0x0A, 0x03, 0x03), 1),
                    },
                },
            });
            fond.Children.Add(grille);
            Content = fond;

            Choisir = ChoisirLeJeu;
            _ecrans[EcranId.Accueil] = new EcranAccueil(_c, _th, _accueil, reglages);
            _ecrans[EcranId.Connexion] = new EcranConnexion(_c, _th);
            _ecrans[EcranId.Code] = new EcranCode(_c, _th);
            _ecrans[EcranId.Jouer] = new EcranJouer(_c, _th);
            _ecrans[EcranId.Options] = new EcranOptions(_c, _th, () => Choisir(), _accueil);
            _ecrans[EcranId.Installation] = new EcranInstallation(_c, _th, () => Choisir());

            _c.Change += Actualiser;
            _accueil.Source.Change += Actualiser;
            _comportement = new ComportementFenetre(this, _c, _accueil.Options, _accueil.Musique, actif => _fondAnime?.Activer(actif));
            Actualiser();
            Opened += (_, _) => ReleverEcran();
            PositionChanged += (_, _) => ReleverEcran();
            if (demarrer) Opened += (_, _) =>
            {
                // Étape D1b-207 : « --jouer » de ce démarrage, puis ceux relayés par les démarrages suivants.
                string? demande = Program.BrancherDemandesJouer(id => Dispatcher.UIThread.Post(() =>
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Activate();
                    _ = _c.JouerAvecCompte(id);
                }));
                _c.Demarrer(demande);
                _accueil.Source.Demarrer();
            };
            Closed += (_, _) =>
            {
                _c.Change -= Actualiser; _accueil.Source.Change -= Actualiser;
                _comportement.Dispose(); _fondAnime?.Activer(false); _accueil.Source.Dispose(); _c.Dispose();
            };
        }

        /// <summary>Comment choisir Dofus.exe (la boîte de Windows ; remplaçable dans les tests).</summary>
        public Func<Task<string?>> Choisir { get; set; }

        public ControleurLanceur Controleur => _c;

        public EcranBase EcranDe(EcranId id) => _ecrans[id];

        public EcranBase EcranCourant => _ecrans[_c.Ecran];

        /// <summary>L'accueil et les options (DL-07).</summary>
        public ServicesAccueil Accueil => _accueil;

        /// <summary>Le fond animé (null sans image).</summary>
        public FondAnime? Fond => _fondAnime;

        public ComportementFenetre Comportement => _comportement;

        /// <summary>Le contrôleur réel : client du nouveau lien, session du profil, chaîne de lancement par défaut.</summary>
        public static ControleurLanceur Assembler(ITransportLanceur? transport, IMagasinPreferences? magasin, Action<Action>? surLeFil = null)
        {
            var reglages = ReglagesLanceur.Actuels;
            var client = new ClientLanceur(transport, reglages);
            var session = new SessionLanceur(magasin, new Appareil.EmpreinteAppareil()); // empreinte du matériel (DL-09)
            var chercheur = new ChercheurClient(magasin, reglages);
            var services = new ServicesLancement { Client = client, Chercheur = chercheur, Ecran = EcranDeTravail };
            // Entrée directe (DL-07) : une étape après « arguments », qui lit le personnage choisi au moment de jouer.
            ControleurLanceur? controleur = null;
            var options = magasin == null ? Reels.Options : new OptionsJoueur(magasin, reglages);
            controleur = new ControleurLanceur(client, session, chercheur,
                // Contrôle des fichiers du jeu (DL-12) : « controle » après « client », « modules » après « demarrage ».
                // Recette DL-17 : premier téléchargement, mise à jour (après « controle ») et rapports (après « surveillance »).
                () => BranchementsLanceur.Brancher(Controle.ControleDuJeu.Brancher(
                    EtapeEntreeDirecte.Brancher(EtapesParDefaut.Chaine(services), options, reglages, () => controleur?.PersonnageChoisi), transport),
                    annonce: phrase => Console.WriteLine($"[Launcher] {phrase}"), transport: transport),
                TextesLanceur.Actuels, reglages, surLeFil ?? (a => Dispatcher.UIThread.Post(a)),
                // Lot L01 : « Réparer les fichiers », décors, et le retour arrière du launcher dit à l'ouverture.
                entretien: new EntretienDuJeu(() => Distribution.ServiceDistribution.SiConfiguree(), () => chercheur.Chercher().Chemin,
                    () => (options.Qualite == QualiteDecors.Hd, options.Qualite == QualiteDecors.QuatreK), AppContext.BaseDirectory),
                installe: PointEntree.EstInstalle(), annonce: Program.AnnonceAuDemarrage);
            return controleur;
        }

        private void Actualiser()
        {
            var ecran = _ecrans[_c.Ecran];
            if (!ReferenceEquals(_contenu.Content, ecran)) _contenu.Content = ecran;
            ecran.Actualiser();

            EcranId actif = _c.Ecran is EcranId.Connexion or EcranId.Code ? EcranId.Jouer : _c.Ecran == EcranId.Installation ? EcranId.Options : _c.Ecran;
            foreach (var (id, b) in _onglets) b.Classes.Set("actif", id == actif);
            foreach (var (nom, b) in _boutonsLiens) b.IsVisible = UI.Accueil.SourceAccueil.LienSur(_reglagesLiens.Lien(nom));

            _pastille.Background = _c.ServeurEnLigne == true ? _th.Vert : _c.ServeurEnLigne == false ? _th.Rouge : _th.TexteDoux;
            // Un certificat refusé n'est pas « Hors ligne » : on le dit (DL-10), le détail est dans Options.
            _etatServeur.Text = _t.T(_c.ServeurEnLigne == true ? "barre.enLigne"
                : _c.ServeurEnLigne == false ? (_c.CertificatRefuse ? "barre.certificatRefuse" : "barre.horsLigne") : "barre.verification");
            // DL-18 (défaut n° 5) : la version du jeu et celle du launcher, chacune nommée.
            // D1b-224 (L2) : le jeu réellement installé (son fichier version), sinon ce que dit le serveur.
            _version.Text = _t.T("barre.version", _c.VersionDuJeu, Distribution.VersionMinimale.DuLauncher());

            // DL-18 (défaut n° 8) : un fichier de réglages abîmé se dit au joueur quand rien d'autre n'est à dire.
            var illisibles = _c.FichiersIllisibles;
            bool reglageAbime = _c.Message.Length == 0 && !_c.EnJeu && illisibles.Count > 0;
            _message.Text = _c.Message.Length > 0 ? _c.Message
                : _c.EnJeu ? _t.T("barre.enJeu")
                : reglageAbime ? _t.T("barre.reglageIllisible", NomsDe(illisibles))
                : _c.Annonce.Length > 0 ? _c.Annonce
                : _c.Compte == null ? _t.T("barre.connecteToi")
                : _c.JeuATelecharger ? _t.T("barre.jeuATelecharger")
                : !_c.Recherche.Trouve ? _t.T("barre.jeuIntrouvable")
                : _t.T("barre.pret");
            _message.Classes.Set("erreur", _c.MessageEstErreur || reglageAbime);

            _progression.IsVisible = _c.AvancementEnCours;
            _progression.IsIndeterminate = _c.AvancementEnCours && _c.Avancement == null;
            _progression.Value = _c.Avancement ?? 0;

            _jouer.Content = _t.T(_c.Compte == null ? "barre.seConnecter" : "barre.jouer").ToUpperInvariant();
            _jouer.IsEnabled = !_c.Occupe && !_c.EnJeu;
        }

        /// <summary>Les noms des fichiers abîmés (sans leur dossier : rien du profil Windows à l'écran).</summary>
        private static string NomsDe(IReadOnlyList<string> chemins)
            => string.Join(", ", System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(chemins, c =>
            {
                string nom = System.IO.Path.GetFileName(c);
                return nom.StartsWith(FichierJson.PrefixeRessource, StringComparison.Ordinal) ? nom.Substring(FichierJson.PrefixeRessource.Length) : nom;
            }), StringComparer.OrdinalIgnoreCase));

        private async Task<string?> ChoisirLeJeu()
        {
            var fichiers = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType(_t.T("installation.filtre")) { Patterns = new[] { ReglagesLanceur.Actuels.ExeDuJeu } } },
            });
            return fichiers.Count > 0 ? fichiers[0].TryGetLocalPath() : null;
        }

        private static Bitmap? ImageDeFond(string nom)
        {
            try
            {
                using var flux = typeof(FenetreLanceur).Assembly.GetManifestResourceStream("Astresang.Launcher.Donnees." + nom);
                return flux == null ? null : new Bitmap(flux);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Launcher] Image de fond illisible ({nom}) : {ex.Message}");
                return null;
            }
        }

        private static void Ouvrir(string adresse)
        {
            if (!Uri.TryCreate(adresse, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
            try { Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true }); }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Lien non ouvert : {ex.Message}"); }
        }

        /// <summary>
        /// La surface de travail de l'écran de la fenêtre (sans la barre des tâches), relevée sur le fil de l'interface
        /// à l'ouverture et quand la fenêtre bouge : le lancement, lui, tourne hors de ce fil et ne lit que ce relevé.
        /// </summary>
        private static (int, int)? _ecranReleve;

        private void ReleverEcran()
        {
            try
            {
                var s = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
                if (s != null) _ecranReleve = (s.WorkingArea.Width, s.WorkingArea.Height);
            }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Écran non relevé : {ex.Message}"); }
        }

        private static (int, int) EcranDeTravail()
            => _ecranReleve ?? (ReglagesLanceur.Actuels.LargeurEcranRepli, ReglagesLanceur.Actuels.HauteurEcranRepli);
    }

    /// <summary>Un serveur qui ne répond jamais (fenêtre sans services d'accueil donnés : aucun appel réseau).</summary>
    internal sealed class TransportMuet : ITransportLanceur
    {
        public Task<(bool Arrivee, int Http, string Json)> Envoyer(System.Net.Http.HttpMethod methode, string route, string corps, TimeSpan delai, System.Threading.CancellationToken annuler)
            => Task.FromResult((false, 0, ""));
    }

    /// <summary>Un site qui ne répond jamais.</summary>
    internal sealed class SiteMuet : ITransportSite
    {
        public Task<(bool Arrivee, int Http, string Json)> Lire(string adresse, TimeSpan delai, System.Threading.CancellationToken annuler)
            => Task.FromResult((false, 0, ""));
    }
}
