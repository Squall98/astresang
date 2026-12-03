using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Astresang.Launcher.UI.Accueil;
using Astresang.Launcher.UI.Options;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Options : les options du joueur (étape DL-07 : son, fond animé ou fixe, launcher pendant le jeu, HD/4K,
    /// entrée directe avec le dernier personnage [RF.6]), puis le socle de DL-02 (où est le jeu, le serveur, à
    /// propos). Chaque choix s'enregistre tout de suite dans le profil (<see cref="OptionsJoueur"/>). Textes par clé
    /// (<c>options.*</c>).
    /// </summary>
    public sealed class EcranOptions : EcranBase
    {
        private readonly TextBlock _chemin;
        private readonly TextBlock _versionServeur;
        private readonly TextBlock _certificat;
        private readonly TextBox _adresse;
        private readonly TextBox _empreintes;
        private readonly TextBlock _message;
        private readonly TextBlock _code;
        private readonly TextBlock _codeCopie;
        private readonly Func<Task<string?>> _choisirFichier;
        private readonly ServicesAccueil _services;
        private readonly OptionsJoueur _o;

        private readonly ToggleSwitch _musique;
        private readonly ToggleSwitch _fond;
        private readonly ToggleSwitch _entreeDirecte;
        private readonly TextBlock _dernier;
        private readonly RadioButton _reduire;
        private readonly RadioButton _rester;
        private readonly RadioButton _standard;
        private readonly RadioButton _hd;
        private readonly RadioButton _quatreK;
        private readonly TextBlock _etatPacks;
        private bool _remplissage;
        private bool _occupeAvant;
        private string _packsLusPour = "";
        private readonly UI.Installation.PanneauMiseAJour? _fichiers;

        public EcranOptions(ControleurLanceur c, Theme th, Func<Task<string?>> choisirFichier, ServicesAccueil services) : base(c, th)
        {
            _choisirFichier = choisirFichier;
            _services = services;
            _o = services.Options;

            // ─── Les options du joueur ─────────────────────────────────────────────────────
            _musique = Interrupteur("options.musique", "OptionMusique", v => _o.Musique = v);
            _fond = Interrupteur("options.fondAnime", "OptionFond", v => _o.FondAnime = v);

            _reduire = Choix("options.pendantJeuReduire", "pendant-jeu", "OptionReduire", () => _o.PendantJeu = PendantLeJeu.Reduire);
            _rester = Choix("options.pendantJeuRester", "pendant-jeu", "OptionRester", () => _o.PendantJeu = PendantLeJeu.Rester);
            var pendant = new StackPanel { Spacing = 4 };
            pendant.Children.Add(Texte("options.pendantJeu", "doux"));
            pendant.Children.Add(_reduire);
            pendant.Children.Add(_rester);

            _standard = Choix("options.qualiteStandard", "qualite", "OptionStandard", () => _o.Qualite = QualiteDecors.Standard);
            _hd = Choix("options.qualiteHd", "qualite", "OptionHd", () => _o.Qualite = QualiteDecors.Hd);
            _quatreK = Choix("options.qualite4k", "qualite", "Option4k", () => _o.Qualite = QualiteDecors.QuatreK);
            _etatPacks = new TextBlock { Name = "EtatPacks", Classes = { "doux" }, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var qualite = new StackPanel { Spacing = 4 };
            qualite.Children.Add(Texte("options.qualite", "doux"));
            var ligneQualite = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            ligneQualite.Children.Add(_standard);
            ligneQualite.Children.Add(_hd);
            ligneQualite.Children.Add(_quatreK);
            qualite.Children.Add(ligneQualite);
            qualite.Children.Add(_etatPacks);

            _entreeDirecte = Interrupteur("options.entreeDirecte", "OptionEntreeDirecte", v => _o.EntreeDirecte = v);
            _dernier = new TextBlock { Name = "DernierPersonnage", Classes = { "doux" }, TextWrapping = TextWrapping.Wrap, FontSize = 12 };

            var joueur = new StackPanel { Spacing = 10 };
            joueur.Children.Add(_musique);
            joueur.Children.Add(_fond);
            joueur.Children.Add(pendant);
            joueur.Children.Add(qualite);
            joueur.Children.Add(_entreeDirecte);
            joueur.Children.Add(_dernier);

            // ─── Le jeu, le serveur, à propos (DL-02) ──────────────────────────────────────
            _chemin = new TextBlock { Name = "CheminDuJeu", TextWrapping = TextWrapping.Wrap };
            _message = LigneMessage("MessageOptions");
            var boutons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            boutons.Children.Add(Bouton("options.rechercher", "secondaire", () => C.RechercherLeJeu(), "BoutonRechercherJeu"));
            boutons.Children.Add(Bouton("options.choisir", "secondaire", Choisir, "BoutonChoisirJeu"));
            var jeu = new StackPanel { Spacing = 8 };
            jeu.Children.Add(Texte("options.dossierClient", "doux"));
            jeu.Children.Add(_chemin);
            jeu.Children.Add(boutons);
            jeu.Children.Add(_message);

            // L'adresse du serveur et, juste à côté, l'empreinte de sa clé (DL-10, vu par D1a-28) : appliquées au
            // prochain démarrage du launcher (le relais les lit en démarrant).
            var distant = C.Serveur;
            // L01 : sans adresse écrite par le joueur, celle de la liste signée compte.
            string effective = Distribution.RelaisSigne.Adresse(distant.Adresse, Distribution.RelaisSigne.Actuel);
            bool local = UI.Compte.ServeurDistant.EstLocale(effective);
            var serveur = new StackPanel { Spacing = 6 };
            serveur.Children.Add(new TextBlock { Text = T.T("options.serveurAdresse", local ? T.T("options.serveurLocal") : effective) });
            if (!local) serveur.Children.Add(Texte("options.chiffre", "doux"));
            _certificat = new TextBlock { Name = "CertificatRefuse", TextWrapping = TextWrapping.Wrap, Classes = { "erreur" }, IsVisible = false };
            serveur.Children.Add(_certificat);
            _adresse = new TextBox { Name = "ChampAdresseServeur", Text = distant.Adresse, Watermark = Contract.LocalIp };
            _empreintes = new TextBox { Name = "ChampEmpreinte", Text = distant.Empreintes, Watermark = T.T("options.empreinteIndice"), TextWrapping = TextWrapping.Wrap };
            serveur.Children.Add(Texte("options.serveurAdresseChamp", "doux"));
            serveur.Children.Add(_adresse);
            serveur.Children.Add(Texte("options.empreinteChamp", "doux"));
            serveur.Children.Add(_empreintes);
            if (local) serveur.Children.Add(Texte("options.empreinteLocale", "doux"));
            serveur.Children.Add(Bouton("options.serveurEnregistrer", "secondaire", () => C.EnregistrerServeur(_adresse.Text ?? "", _empreintes.Text ?? ""), "BoutonEnregistrerServeur"));

            _versionServeur = new TextBlock { Name = "VersionServeurOptions", Classes = { "doux" } };
            var apropos = new StackPanel { Spacing = 6 };
            apropos.Children.Add(new TextBlock { Text = T.T("options.versionLauncher", Distribution.VersionMinimale.DuLauncher()), Classes = { "doux" } });
            apropos.Children.Add(_versionServeur);
            apropos.Children.Add(Texte("options.langue", "doux"));

            // « Copier mon code d'appareil » (DL-09) : pour déclarer un foyer auprès du staff [S1.4, RF.11].
            _code = new TextBlock { Name = "CodeAppareil", FontSize = 18, FontWeight = FontWeight.Bold };
            _codeCopie = new TextBlock { Name = "CodeAppareilCopie", Classes = { "doux" }, TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
            var appareil = new StackPanel { Spacing = 8 };
            appareil.Children.Add(Texte("appareil.explication", "doux"));
            appareil.Children.Add(_code);
            appareil.Children.Add(Bouton("appareil.copier", "secondaire", CopierCode, "BoutonCopierCodeAppareil"));
            appareil.Children.Add(_codeCopie);

            var gauche = new StackPanel { Spacing = 14 };
            gauche.Children.Add(Panneau("options.joueur", joueur, "PanneauOptionsJoueur"));
            var droite = new StackPanel { Spacing = 14 };
            droite.Children.Add(Panneau("options.jeu", jeu, "PanneauJeu"));
            if (C.PeutEntretenir)
            {
                // « Réparer les fichiers » et les packs HD/4K (DL-08, posés au lot L01), visibles sans défiler.
                _fichiers = new UI.Installation.PanneauMiseAJour(C.Reparer, decors: C.InstallerDecors, avecTitre: false) { Name = "FichiersDuJeu" };
                droite.Children.Add(PanneauTitre(_fichiers.Titre, _fichiers, "PanneauFichiersDuJeu"));
            }
            droite.Children.Add(Panneau("options.serveur", serveur, "PanneauServeurOptions"));
            droite.Children.Add(Panneau("options.apropos", apropos, "PanneauAPropos"));
            droite.Children.Add(Panneau("appareil.titre", appareil, "PanneauCodeAppareil"));
            // « Le jeu ne se lance pas ? » (DL-15, branché par la recette DL-17), encadré comme les autres panneaux (DL-18, défaut n° 9).
            var signaler = new Rapports.PanneauSignaler(C.SignalerLeLancement, avecTitre: false) { Name = "SignalerLancement" };
            droite.Children.Add(PanneauTitre(signaler.Titre, signaler, "PanneauSignalerLancement"));
            Content = new ScrollViewer { Content = DeuxColonnes(gauche, droite, "*", "*"), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

            _o.Change += Actualiser;
        }

        public override EcranId Id => EcranId.Options;

        private ToggleSwitch Interrupteur(string cle, string nom, Action<bool> poser)
        {
            var t = new ToggleSwitch { Name = nom, Content = T.T(cle), OnContent = T.T("options.oui"), OffContent = T.T("options.non") };
            t.IsCheckedChanged += (_, _) => { if (!_remplissage) poser(t.IsChecked == true); };
            return t;
        }

        private RadioButton Choix(string cle, string groupe, string nom, Action poser)
        {
            var r = new RadioButton { Name = nom, Content = T.T(cle), GroupName = groupe };
            r.IsCheckedChanged += (_, _) => { if (!_remplissage && r.IsChecked == true) poser(); };
            return r;
        }

        private async void Choisir()
        {
            string? chemin = await _choisirFichier();
            if (!string.IsNullOrEmpty(chemin)) C.ChoisirLeJeu(chemin);
        }

        /// <summary>Met le code dans le presse-papiers (rien d'autre ne part, rien n'est envoyé).</summary>
        private async void CopierCode()
        {
            string code = C.CodeAppareil;
            if (code.Length == 0) { _codeCopie.Text = T.T("appareil.indisponible"); return; }
            try
            {
                var pp = TopLevel.GetTopLevel(this)?.Clipboard;
                if (pp == null) { _codeCopie.Text = T.T("appareil.copieImpossible"); return; }
                await pp.SetTextAsync(code);
                _codeCopie.Text = T.T("appareil.copie");
            }
            catch (Exception) { _codeCopie.Text = T.T("appareil.copieImpossible"); }
        }

        public override void Actualiser()
        {
            _code.Text = C.CodeAppareil.Length > 0 ? C.CodeAppareil : T.T("appareil.indisponible");
            _remplissage = true;
            try
            {
                _musique.IsChecked = _o.Musique;
                _fond.IsChecked = _o.FondAnime;
                _reduire.IsChecked = _o.PendantJeu == PendantLeJeu.Reduire;
                _rester.IsChecked = _o.PendantJeu == PendantLeJeu.Rester;
                _standard.IsChecked = _o.Qualite == QualiteDecors.Standard;
                _hd.IsChecked = _o.Qualite == QualiteDecors.Hd;
                _quatreK.IsChecked = _o.Qualite == QualiteDecors.QuatreK;
                _entreeDirecte.IsChecked = _o.EntreeDirecte;
            }
            finally { _remplissage = false; }

            string nomDernier = "";
            if (_o.DernierPersonnage is long id)
                foreach (var p in C.Personnages) if (p.Id == id) nomDernier = p.Nom;
            _dernier.Text = nomDernier.Length > 0 ? T.T("options.dernierPersonnage", nomDernier) : T.T("options.dernierPersonnageAucun");

            _chemin.Text = C.Recherche.Trouve ? CheminLisible(C.Recherche.Chemin) : T.T("options.introuvable");
            _chemin.Classes.Set("erreur", !C.Recherche.Trouve);
            _certificat.IsVisible = C.CertificatRefuse;
            _certificat.Text = C.CertificatRefuse ? T.T("options.certificatRefuse", C.HoteRefuse) : "";
            _versionServeur.Text = C.VersionServeur.Length > 0 ? T.T("options.versionServeur", C.VersionServeur) : "";
            Remplir(_message);
            _fichiers?.Permettre(!C.Occupe && !C.EnJeu, _o.Qualite != QualiteDecors.Standard);
            // L'état des packs se relit quand un travail se finit (décors posés, mise à jour).
            if (_occupeAvant && !C.Occupe) _packsLusPour = "";
            _occupeAvant = C.Occupe;
            LirePacks();
        }

        /// <summary>L'état des packs se lit sur le disque, hors du fil de l'interface, une fois par jeu trouvé.</summary>
        private void LirePacks()
        {
            string chemin = C.Recherche.Trouve ? C.Recherche.Chemin : "";
            if (chemin == _packsLusPour) return;
            _packsLusPour = chemin;
            if (chemin.Length == 0) { _etatPacks.Text = T.T("options.packsSansJeu"); return; }
            _etatPacks.Text = T.T("options.packsLecture");
            var lire = _services.Packs;
            _ = Task.Run(() => lire(chemin)).ContinueWith(t =>
            {
                var (hd, k4) = t.IsCompletedSuccessfully ? t.Result : (false, false);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_packsLusPour != chemin) return;
                    _etatPacks.Text = T.T("options.packsEtat", T.T(hd ? "options.packInstalle" : "options.packAbsent"), T.T(k4 ? "options.packInstalle" : "options.packAbsent"));
                });
            }, TaskScheduler.Default);
        }
    }
}
