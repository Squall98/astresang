using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// « Où installer Astresang ? » (lot L01, INV-005) : le seul écran d'un exe neuf, avant tout serveur, relais ou
    /// verrou. Le look des autres écrans (<see cref="Theme"/>), textes par clé (<c>ouInstaller.*</c>).
    /// </summary>
    public sealed class FenetreInstallation : Window
    {
        private readonly AssistantInstallation _assistant;
        private readonly TextBox _dossier;
        private readonly TextBlock _etat;
        private readonly Button _installer;
        private readonly Button _parcourir;
        private readonly Button _annuler;
        private bool _occupe;

        public FenetreInstallation() : this(new AssistantInstallation(), ReglagesLanceur.Actuels) { }

        public FenetreInstallation(AssistantInstallation assistant, ReglagesLanceur reglages)
        {
            _assistant = assistant;
            TextesLanceur t = assistant.Textes;
            var th = new Theme(reglages);
            Styles.Add(th.Styles());

            Title = t.T("ouInstaller.fenetre");
            Width = reglages.LargeurInstallation;
            Height = reglages.HauteurInstallation;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = th.Ombre;
            FontFamily = th.PoliceTexte;

            TextBlock Texte(string cle, params string[] classes)
            {
                var b = new TextBlock { Text = t.T(cle), TextWrapping = TextWrapping.Wrap };
                foreach (string c in classes) b.Classes.Add(c);
                return b;
            }

            _dossier = new TextBox { Name = "ChampDossierInstallation", Text = assistant.DossierPropose };
            _parcourir = new Button { Name = "BoutonParcourir", Content = t.T("ouInstaller.parcourir"), Classes = { "secondaire" }, Margin = new Thickness(10, 0, 0, 0) };
            var ligne = new DockPanel();
            DockPanel.SetDock(_parcourir, Dock.Right);
            ligne.Children.Add(_parcourir);
            ligne.Children.Add(_dossier);

            _etat = new TextBlock { Name = "EtatDossierInstallation", TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
            _installer = new Button { Name = "BoutonInstaller", Content = t.T("ouInstaller.installer"), Classes = { "primaire" }, IsDefault = true };
            _annuler = new Button { Name = "BoutonAnnulerInstallation", Content = t.T("ouInstaller.annuler"), Classes = { "secondaire" }, IsCancel = true };
            var boutons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            boutons.Children.Add(_annuler);
            boutons.Children.Add(_installer);

            var pile = new StackPanel { Spacing = 14, Margin = new Thickness(28) };
            pile.Children.Add(new TextBlock
            {
                Text = t.T("ouInstaller.titre"), FontFamily = th.PoliceTitre, FontSize = 24, FontWeight = FontWeight.Bold,
                Foreground = th.Or, TextWrapping = TextWrapping.Wrap,
            });
            pile.Children.Add(Texte("ouInstaller.texte"));
            pile.Children.Add(ligne);
            pile.Children.Add(_etat);
            pile.Children.Add(Texte("ouInstaller.suite", "doux"));
            pile.Children.Add(boutons);
            Content = pile;

            ChoisirDossier = OuvrirLeSelecteur;
            _dossier.TextChanged += (_, _) => Juger();
            _parcourir.Click += async (_, _) => await Parcourir();
            _installer.Click += async (_, _) => await Installer();
            _annuler.Click += (_, _) => Close();
            Closing += (_, e) => e.Cancel = _occupe;   // jamais fermée au milieu d'une copie
            Juger();
        }

        /// <summary>Comment choisir un dossier (la boîte de Windows ; remplaçable dans les tests).</summary>
        public Func<Task<string?>> ChoisirDossier { get; set; }

        private void Juger()
        {
            var (permis, phrase) = _assistant.Juger(_dossier.Text ?? "");
            _etat.Text = phrase;
            _etat.Classes.Set("erreur", !permis);
            _installer.IsEnabled = permis && !_occupe;
        }

        private async Task Parcourir()
        {
            string? choisi = await ChoisirDossier();
            if (string.IsNullOrEmpty(choisi)) return;
            _dossier.Text = _assistant.DepuisLeChoix(choisi);
            Juger();
        }

        private async Task Installer()
        {
            if (_occupe) return;
            Verrouiller(true);
            _etat.Classes.Set("erreur", false);
            _etat.Text = _assistant.Textes.T("ouInstaller.enCours");
            string echec = await _assistant.InstallerAsync(_dossier.Text ?? "");
            Verrouiller(false);
            if (echec.Length == 0) { Close(); return; }
            _etat.Text = echec;
            _etat.Classes.Set("erreur", true);
        }

        private void Verrouiller(bool occupe)
        {
            _occupe = occupe;
            _installer.IsEnabled = _annuler.IsEnabled = _parcourir.IsEnabled = _dossier.IsEnabled = !occupe;
        }

        private async Task<string?> OuvrirLeSelecteur()
        {
            var choix = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = _assistant.Textes.T("ouInstaller.titre") });
            return choix.Count > 0 ? choix[0].TryGetLocalPath() : null;
        }
    }
}
