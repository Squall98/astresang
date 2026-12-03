using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Astresang.Launcher.UI.Compte;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Connexion (look A) : identifiant, mot de passe, « Rester connecté sur ce PC (30 jours) », « Se connecter »,
    /// puis « Se connecter avec le site » (DL-10 : le navigateur s'ouvre, le launcher attend son retour et se
    /// connecte tout seul ; « Annuler » pendant l'attente). Après 3 mots de passe refusés : « Mot de passe oublié ? »
    /// mène au site. À droite, « Comptes sur ce PC » : un clic pour entrer, « Oublier » pour retirer le compte.
    /// Contrat : <c>POST /api/lanceur/connexion</c>, <c>site/demande</c>, <c>site/echanger</c>, <c>reprendre</c>.
    /// </summary>
    public sealed class EcranConnexion : EcranBase
    {
        private readonly TextBox _identifiant;
        private readonly TextBox _motDePasse;
        private readonly CheckBox _rester;
        private readonly Button _seConnecter;
        private readonly Button _site;
        private readonly Button _annulerSite;
        private readonly Button _aide;
        private readonly TextBlock _message;
        private readonly StackPanel _comptes;
        private readonly TextBlock _comptesVide;
        private IReadOnlyList<CompteMemorise>? _comptesMontres;

        public EcranConnexion(ControleurLanceur c, Theme th) : base(c, th)
        {
            _identifiant = new TextBox { Name = "ChampIdentifiant", Watermark = T.T("connexion.identifiantIndice") };
            _motDePasse = new TextBox { Name = "ChampMotDePasse", PasswordChar = '•', RevealPassword = false };
            _rester = new CheckBox { Name = "CaseRester", IsChecked = true, Content = T.T("connexion.rester") };
            _seConnecter = Bouton("connexion.seConnecter", "primaire", Envoyer, "BoutonSeConnecter");
            _seConnecter.HorizontalAlignment = HorizontalAlignment.Stretch;
            _message = LigneMessage("MessageConnexion");

            _site = Bouton("connexion.avecLeSite", "secondaire", ParLeSite, "BoutonSite");
            _site.HorizontalAlignment = HorizontalAlignment.Stretch;
            _annulerSite = Bouton("site.annuler", "lien", () => C.AnnulerSite(), "BoutonAnnulerSite");
            _annulerSite.IsVisible = false;
            _aide = Bouton("connexion.aideSite", "lien", () => C.OuvrirAideDuSite(), "BoutonAideSite");
            _aide.IsVisible = false;

            _motDePasse.KeyDown += (_, e) => { if (e.Key == Key.Enter) Envoyer(); };
            _identifiant.KeyDown += (_, e) => { if (e.Key == Key.Enter) _motDePasse.Focus(); };

            var form = new StackPanel { Spacing = 8 };
            form.Children.Add(Texte("connexion.identifiant", "doux"));
            form.Children.Add(_identifiant);
            form.Children.Add(Texte("connexion.motDePasse", "doux"));
            form.Children.Add(_motDePasse);
            form.Children.Add(_rester);
            form.Children.Add(_seConnecter);
            form.Children.Add(_aide);
            form.Children.Add(new TextBlock { Text = T.T("connexion.ou"), HorizontalAlignment = HorizontalAlignment.Center, Classes = { "doux" } });
            form.Children.Add(_site);
            form.Children.Add(Texte("connexion.avecLeSiteBientot", "doux"));
            form.Children.Add(_annulerSite);
            form.Children.Add(_message);
            var gauche = Panneau("connexion.titre", form, "PanneauConnexion");
            gauche.Width = 400;
            gauche.VerticalAlignment = VerticalAlignment.Top;

            _comptes = new StackPanel { Name = "ListeComptes", Spacing = 6 };
            _comptesVide = Texte("connexion.comptesVide", "doux");
            var memoire = new StackPanel { Spacing = 10 };
            memoire.Children.Add(_comptes);
            memoire.Children.Add(_comptesVide);
            memoire.Children.Add(Texte("connexion.memoire", "doux"));
            memoire.Children.Add(Texte("connexion.rappel", "doux"));
            var droite = Panneau("connexion.comptesTitre", memoire, "PanneauMemoire");
            droite.Width = 320;
            droite.VerticalAlignment = VerticalAlignment.Top;

            var d = new DockPanel();
            DockPanel.SetDock(gauche, Dock.Left);
            DockPanel.SetDock(droite, Dock.Right);
            d.Children.Add(gauche);
            d.Children.Add(droite);
            d.Children.Add(new Panel());
            Content = d;
        }

        public override EcranId Id => EcranId.Connexion;

        /// <summary>Pour les tests : remplit le formulaire comme le ferait le joueur.</summary>
        public void Remplir(string identifiant, string motDePasse, bool rester = true)
        {
            _identifiant.Text = identifiant;
            _motDePasse.Text = motDePasse;
            _rester.IsChecked = rester;
        }

        public void Envoyer()
        {
            string id = _identifiant.Text ?? "";
            string mdp = _motDePasse.Text ?? "";
            bool rester = _rester.IsChecked == true;
            _ = C.SeConnecter(id, mdp, rester);
            _motDePasse.Text = ""; // le mot de passe ne reste pas dans la fenêtre, même refusé
        }

        public void ParLeSite() => _ = C.SeConnecterAvecLeSite();

        public override void Actualiser()
        {
            _seConnecter.IsEnabled = !C.Occupe;
            _site.IsEnabled = !C.Occupe;
            _annulerSite.IsVisible = C.AttenteSite;
            _aide.IsVisible = C.RenvoiSite && C.SiteConnu;
            Remplir(_message);
            if (C.Compte != null) _motDePasse.Text = "";

            if (!ReferenceEquals(_comptesMontres, C.ComptesSurCePc))
            {
                _comptesMontres = C.ComptesSurCePc;
                _comptes.Children.Clear();
                foreach (var compte in _comptesMontres) _comptes.Children.Add(Ligne(compte));
            }
            _comptesVide.IsVisible = _comptesMontres.Count == 0;
            foreach (var b in _comptes.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())) b.IsEnabled = !C.Occupe;
        }

        /// <summary>Une ligne de « Comptes sur ce PC » : le pseudo (un clic pour entrer) et « Oublier ».</summary>
        private Grid Ligne(CompteMemorise compte)
        {
            string nom = compte.Pseudo.Length > 0 ? compte.Pseudo : T.T("connexion.compteSansPseudo", compte.Id);
            var entrer = new Button
            {
                Name = "CompteMemorise" + compte.Id,
                Content = nom,
                Classes = { "secondaire" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            ToolTip.SetTip(entrer, T.T("connexion.compteEntrer"));
            entrer.Click += (_, _) => _ = C.EntrerAvec(compte.Id);
            var oublier = new Button { Name = "OublierCompte" + compte.Id, Content = T.T("connexion.compteOublier"), Classes = { "lien" } };
            ToolTip.SetTip(oublier, T.T("connexion.compteOublierIndice"));
            oublier.Click += (_, _) => _ = C.OublierCompte(compte.Id);
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
            Grid.SetColumn(entrer, 0);
            Grid.SetColumn(oublier, 2);
            g.Children.Add(entrer);
            g.Children.Add(oublier);
            return g;
        }
    }
}
