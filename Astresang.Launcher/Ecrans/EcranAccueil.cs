using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Accueil;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Accueil (look A, étape DL-07) : à gauche la dernière mise à jour (résumé et lien vers les notes, S8.15) ; à
    /// droite l'état du serveur (en ligne, maintenance, fermé, joueurs en jeu, compte à rebours d'un redémarrage
    /// prévu), les liens officiels et le rappel anti-arnaque ; en bas les actualités du site (DP-18). Le contenu
    /// vient de <see cref="SourceAccueil"/> (hors du fil de l'interface) ; serveur muet : « hors ligne », sans gel.
    /// Tous les textes par clé (<c>accueil.*</c>), toutes les valeurs dans <c>reglages-lanceur.json</c>.
    /// </summary>
    public sealed class EcranAccueil : EcranBase
    {
        private readonly SourceAccueil _s;
        private readonly ServicesAccueil _services;
        private readonly ReglagesLanceur _r;
        private readonly Border _pastille;
        private readonly TextBlock _etat;
        private readonly TextBlock _joueurs;
        private readonly TextBlock _messageServeur;
        private readonly TextBlock _rebours;
        private readonly TextBlock _version;
        private readonly TextBlock _surTitre;
        private readonly TextBlock _titre;
        private readonly TextBlock _texte;
        private readonly Button _lireNote;
        private readonly StackPanel _actualites;
        private readonly DispatcherTimer _seconde;
        private readonly TextBlock _monde;
        private readonly TextBlock _aideHorsLigne;
        private readonly WrapPanel _liens;
        private readonly Border _panneauLiens;
        private readonly TextBlock _rappelSite;
        private int _liensVus = -1;
        private string _lienNote = "";

        public EcranAccueil(ControleurLanceur c, Theme th, ServicesAccueil services, ReglagesLanceur reglages) : base(c, th)
        {
            _services = services;
            _s = services.Source;
            _r = reglages;

            // ─── La dernière mise à jour (ou le mot d'accueil) ─────────────────────────────
            _surTitre = new TextBlock { Name = "AnnonceSurTitre", Classes = { "sur-titre" }, TextWrapping = TextWrapping.Wrap };
            _titre = new TextBlock { Name = "AnnonceTitre", Classes = { "grand-titre" }, TextWrapping = TextWrapping.Wrap };
            _texte = new TextBlock { Name = "AnnonceTexte", Classes = { "doux" }, TextWrapping = TextWrapping.Wrap };
            _lireNote = Bouton("accueil.lireNotes", "secondaire", () => Ouvrir(_lienNote), "BoutonLireNotes");
            _lireNote.HorizontalAlignment = HorizontalAlignment.Left;
            var annonce = new StackPanel { Spacing = 10 };
            annonce.Children.Add(_surTitre);
            annonce.Children.Add(_titre);
            annonce.Children.Add(_texte);
            annonce.Children.Add(_lireNote);
            var carte = Panneau(null, annonce, "CarteAnnonce");
            carte.VerticalAlignment = VerticalAlignment.Top;
            carte.MaxWidth = 480;
            carte.HorizontalAlignment = HorizontalAlignment.Left;

            // ─── Le serveur ────────────────────────────────────────────────────────────────
            _pastille = Pastille(null);
            _etat = new TextBlock { Name = "EtatServeur", FontWeight = FontWeight.SemiBold };
            _joueurs = new TextBlock { Name = "JoueursEnJeu", Classes = { "doux" } };
            _messageServeur = new TextBlock { Name = "MessageServeur", TextWrapping = TextWrapping.Wrap, Classes = { "doux" } };
            _rebours = new TextBlock { Name = "CompteARebours", TextWrapping = TextWrapping.Wrap, Classes = { "erreur" }, FontWeight = FontWeight.SemiBold };
            _version = new TextBlock { Name = "VersionServeur", Classes = { "doux" }, FontSize = 12 };
            // D1b-224 (L3) : le nom du monde vient d'un réglage (celui du serveur, sinon accueil.nom_du_monde).
            _monde = new TextBlock { Name = "NomDuMonde", Text = T.T("accueil.mondeNomme", reglages.NomDuMonde) };
            // D1b-224 (L8) : hors ligne, une phrase d'aide sous l'état.
            _aideHorsLigne = new TextBlock { Name = "AideHorsLigne", TextWrapping = TextWrapping.Wrap, Classes = { "doux" }, IsVisible = false };
            var monde = new StackPanel { Spacing = 2 };
            monde.Children.Add(_monde);
            monde.Children.Add(_etat);
            var ligne = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            ligne.Children.Add(_pastille);
            ligne.Children.Add(monde);
            var serveur = new StackPanel { Spacing = 6 };
            serveur.Children.Add(ligne);
            serveur.Children.Add(_aideHorsLigne);
            serveur.Children.Add(_joueurs);
            serveur.Children.Add(_rebours);
            serveur.Children.Add(_messageServeur);
            serveur.Children.Add(_version);

            // ─── Les liens officiels (seulement ceux qui ont une adresse ; refaits quand la vitrine en apprend, D1b-224) ─
            _liens = new WrapPanel { Orientation = Orientation.Horizontal };

            // ─── Le rappel anti-arnaque ────────────────────────────────────────────────────
            var rappel = new StackPanel { Spacing = 6 };
            var phrase = new TextBlock { Name = "RappelArnaque", TextWrapping = TextWrapping.Wrap, Classes = { "doux" } };
            phrase.Inlines!.Add(new Avalonia.Controls.Documents.Run(T.T("accueil.rappelTitre") + " ") { FontWeight = FontWeight.Bold, Foreground = Th.Texte });
            phrase.Inlines.Add(new Avalonia.Controls.Documents.Run(T.T("accueil.rappel")));
            rappel.Children.Add(phrase);
            rappel.Children.Add(Texte("accueil.rappelLauncher", "doux"));
            _rappelSite = new TextBlock { Name = "RappelSite", TextWrapping = TextWrapping.Wrap, Classes = { "doux" } };
            rappel.Children.Add(_rappelSite);

            var droite = new StackPanel { Spacing = 14, Width = 320 };
            droite.Children.Add(Panneau("accueil.serveur", serveur, "PanneauServeur"));
            _panneauLiens = Panneau("accueil.liens", _liens, "PanneauLiens");
            droite.Children.Add(_panneauLiens);
            PoserLiens();
            droite.Children.Add(Panneau("accueil.securite", rappel, "PanneauRappel"));

            // ─── Les actualités ────────────────────────────────────────────────────────────
            _actualites = new StackPanel { Name = "ListeActualites", Spacing = 8 };
            var actualites = Panneau("accueil.actualites", _actualites, "PanneauActualites");

            // Deux colonnes : l'annonce et les actualités à gauche (l'illustration reste visible au milieu), le serveur,
            // les liens et la sécurité à droite. Chacune défile si la fenêtre est trop basse : rien ne se chevauche.
            var gauche = new StackPanel { Spacing = 14, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
            gauche.Children.Add(carte);
            gauche.Children.Add(actualites);
            carte.MaxWidth = double.PositiveInfinity;
            carte.HorizontalAlignment = HorizontalAlignment.Stretch;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,24,Auto") };
            var defileGauche = new ScrollViewer { Content = gauche, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            var defileDroite = new ScrollViewer { Content = droite, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            Grid.SetColumn(defileGauche, 0);
            Grid.SetColumn(defileDroite, 2);
            g.Children.Add(defileGauche);
            g.Children.Add(defileDroite);
            Content = g;

            _s.Change += Actualiser;
            // Le compte à rebours bouge chaque seconde, sans rien demander au serveur.
            _seconde = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _seconde.Tick += (_, _) => { if (_s.RedemarrageSecondes != null) PoserRebours(); };
            AttachedToVisualTree += (_, _) => _seconde.Start();
            DetachedFromVisualTree += (_, _) => _seconde.Stop();
        }

        public override EcranId Id => EcranId.Accueil;

        /// <summary>Les boutons des liens et la phrase du site, depuis les liens connus (réglages, puis serveur, puis site local).</summary>
        private void PoserLiens()
        {
            _liensVus = _s.VersionDesLiens;
            _liens.Children.Clear();
            var noms = _r.Liste("accueil.liens");
            foreach (string nom in noms.Count > 0 ? noms : new[] { "site", "voter", "discord", "streams" })
            {
                string adresse = _r.Lien(nom);
                if (!SourceAccueil.LienSur(adresse)) continue;
                var b = Bouton("nav." + nom, "secondaire", () => Ouvrir(adresse), "LienAccueil" + nom);
                b.Margin = new Thickness(0, 0, 8, 8);
                _liens.Children.Add(b);
            }
            _panneauLiens.IsVisible = _liens.Children.Count > 0;
            string site = _r.Lien("site");
            _rappelSite.IsVisible = SourceAccueil.LienSur(site);
            _rappelSite.Text = _rappelSite.IsVisible ? T.T("accueil.rappelSite", HoteDe(site)) : "";
            _monde.Text = T.T("accueil.mondeNomme", _r.NomDuMonde);
        }

        public override void Actualiser()
        {
            if (_liensVus != _s.VersionDesLiens) PoserLiens();
            // L'état : la vitrine d'abord ; un ancien serveur sans vitrine, ou pas encore de réponse : la sonde « etat ».
            bool? enLigne = _s.EnLigne == false ? false : _s.EnLigne == true ? true : C.ServeurEnLigne;
            if (_s.EnLigne == null && C.ServeurEnLigne == false) enLigne = false;
            bool vitrine = enLigne == true && _s.EnLigne == true && !_s.SansVitrine;

            string cleEtat = enLigne == null ? "accueil.verification" : enLigne == false ? (C.CertificatRefuse ? "accueil.certificatRefuse" : "accueil.horsLigne")
                : vitrine && _s.Maintenance ? "accueil.maintenance"
                : vitrine && _s.Ouverture.Length > 0 && T.A("accueil.ouverture." + _s.Ouverture) ? "accueil.ouverture." + _s.Ouverture
                : "accueil.enLigne";
            _etat.Text = T.T(cleEtat);
            _aideHorsLigne.IsVisible = enLigne == false && !C.CertificatRefuse;
            _aideHorsLigne.Text = _aideHorsLigne.IsVisible ? T.T("accueil.horsLigneAide") : "";
            bool alerte = vitrine && (_s.Maintenance || _s.Ouverture == "ferme");
            _pastille.Background = enLigne == true ? (alerte ? Th.Or : Th.Vert) : enLigne == false ? Th.Rouge : Th.TexteDoux;

            _joueurs.IsVisible = vitrine && _s.Joueurs != null;
            if (_s.Joueurs is int n)
                _joueurs.Text = _s.Plafond > 0 ? T.T("accueil.joueursSurPlafond", n, _s.Plafond) : T.T(n <= 1 ? "accueil.joueur" : "accueil.joueurs", n);

            _messageServeur.IsVisible = vitrine && _s.MessageServeur.Length > 0;
            _messageServeur.Text = _s.MessageServeur;
            PoserRebours();
            _version.Text = enLigne == true && C.VersionServeur.Length > 0 ? T.T("accueil.versionServeur", C.VersionServeur) : "";
            _version.IsVisible = _version.Text.Length > 0;

            // La dernière mise à jour, ou le mot d'accueil.
            if (_s.DerniereNote is { } note)
            {
                _surTitre.Text = note.Version.Length > 0 ? T.T("accueil.derniereMajVersion", note.Version) : T.T("accueil.derniereMaj");
                _titre.Text = note.Titre;
                _texte.Text = note.Resume;
                _lienNote = note.Lien;
            }
            else
            {
                _surTitre.Text = T.T("accueil.surTitre");
                _titre.Text = T.T("accueil.titre");
                _texte.Text = T.T("accueil.texte");
                _lienNote = "";
            }
            _lireNote.IsVisible = SourceAccueil.LienSur(_lienNote);

            RemplirActualites();
        }

        private void PoserRebours()
        {
            var reste = _s.ResteAvantRedemarrage;
            _rebours.IsVisible = reste != null && _s.EnLigne == true;
            if (reste is not TimeSpan r) { _rebours.Text = ""; return; }
            string duree = Duree(r);
            _rebours.Text = _s.MotifRedemarrage.Length > 0 ? T.T("accueil.redemarrageMotif", duree, _s.MotifRedemarrage) : T.T("accueil.redemarrage", duree);
        }

        /// <summary>« 45 s », « 12 min 05 s », « 1 h 05 » (formes dans <c>accueil.rebours.*</c>).</summary>
        public string Duree(TimeSpan r)
        {
            int s = (int)Math.Ceiling(r.TotalSeconds);
            if (s < 60) return T.T("accueil.rebours.secondes", s);
            if (s < 3600) return T.T("accueil.rebours.minutes", s / 60, s % 60);
            return T.T("accueil.rebours.heures", s / 3600, (s % 3600) / 60);
        }

        private void RemplirActualites()
        {
            _actualites.Children.Clear();
            if (_s.Liste.Count == 0)
            {
                string cle = _s.Actualites switch
                {
                    EtatActualites.Chargement => "accueil.actualitesChargement",
                    EtatActualites.Indisponibles => "accueil.actualitesIndisponibles",
                    EtatActualites.SansAdresse => "accueil.actualitesSansSite",
                    _ => "accueil.actualitesVide",
                };
                _actualites.Children.Add(new TextBlock { Name = "ActualitesEtat", Text = T.T(cle), Classes = { "doux" }, TextWrapping = TextWrapping.Wrap });
                return;
            }
            foreach (var a in _s.Liste)
            {
                var entete = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                string genre = a.EstNote ? (a.Version.Length > 0 ? T.T("accueil.genreNoteVersion", a.Version) : T.T("accueil.genreNote")) : T.T("accueil.genreActualite");
                entete.Children.Add(new Border
                {
                    Background = a.EstNote ? Th.Sang : Th.PanneauClair, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1),
                    Child = new TextBlock { Text = genre.ToUpperInvariant(), FontSize = 11, Foreground = Th.Or },
                });
                entete.Children.Add(new TextBlock { Text = a.Titre, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                if (a.PublieLe is DateTime d)
                    entete.Children.Add(new TextBlock { Text = T.T("accueil.publieLe", d.ToLocalTime()), Classes = { "doux" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var bloc = new StackPanel { Spacing = 2 };
                bloc.Children.Add(entete);
                if (a.Resume.Length > 0)
                    bloc.Children.Add(new TextBlock { Text = a.Resume, Classes = { "doux" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
                if (SourceAccueil.LienSur(a.Lien))
                {
                    string lien = a.Lien;
                    var b = new Button { Content = bloc, Classes = { "lien" }, Name = "Actualite" + a.Id, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(0) };
                    b.Click += (_, _) => Ouvrir(lien);
                    _actualites.Children.Add(b);
                }
                else _actualites.Children.Add(bloc);
            }
        }

        private void Ouvrir(string adresse)
        {
            if (SourceAccueil.LienSur(adresse)) _services.Ouvrir(adresse);
        }

        private static string HoteDe(string adresse) => Uri.TryCreate(adresse, UriKind.Absolute, out var u) ? u.Host : adresse;
    }
}
