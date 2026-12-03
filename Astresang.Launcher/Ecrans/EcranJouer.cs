using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Jouer, connecté (look A, « Compte » fusionné dans « Jouer ») : le compte à gauche (pseudo, gel, e-mail
    /// manquant, se déconnecter), « Mes personnages » à droite. L'entrée directe avec un personnage (RF.6),
    /// l'écran Équipe et les portraits viennent avec DL-07/DL-10 ; le socle choisit le personnage et lance.
    /// </summary>
    public sealed class EcranJouer : EcranBase
    {
        private readonly TextBlock _pseudo;
        private readonly TextBlock _gele;
        private readonly TextBlock _email;
        private readonly WrapPanel _cartes;
        private readonly TextBlock _vide;
        private readonly TextBlock _message;

        public EcranJouer(ControleurLanceur c, Theme th) : base(c, th)
        {
            _pseudo = new TextBlock { Name = "PseudoCompte", FontFamily = th.PoliceTitre, FontSize = 20, FontWeight = FontWeight.Bold };
            _gele = new TextBlock { Name = "MessageGel", TextWrapping = TextWrapping.Wrap, Classes = { "erreur" } };
            _email = Texte("jouer.emailManquant", "doux");
            _email.Name = "EmailManquant";

            var compte = new StackPanel { Spacing = 8 };
            compte.Children.Add(_pseudo);
            compte.Children.Add(new TextBlock { Text = T.T("jouer.compteConnecte"), Foreground = th.Vert, FontSize = 12 });
            compte.Children.Add(_gele);
            compte.Children.Add(_email);
            var deco = Bouton("jouer.deconnexion", "lien", () => _ = C.SeDeconnecter(), "BoutonDeconnexion");
            deco.HorizontalAlignment = HorizontalAlignment.Left;
            compte.Children.Add(deco);
            var gauche = Panneau(null, compte, "PanneauCompte");
            gauche.Width = 260;
            gauche.VerticalAlignment = VerticalAlignment.Top;

            _cartes = new WrapPanel { Name = "ListePersonnages", Orientation = Orientation.Horizontal };
            _vide = new TextBlock { Name = "PersonnagesVide", Classes = { "doux" }, TextWrapping = TextWrapping.Wrap };
            _message = LigneMessage("MessageJouer");
            var liste = new StackPanel { Spacing = 12 };
            liste.Children.Add(_cartes);
            liste.Children.Add(_vide);
            liste.Children.Add(Texte("jouer.indice", "doux"));
            liste.Children.Add(_message);
            var droite = Panneau("jouer.titre", liste, "PanneauPersonnages");
            droite.VerticalAlignment = VerticalAlignment.Top;

            Content = DeuxColonnes(gauche, droite, "Auto", "*");
        }

        public override EcranId Id => EcranId.Jouer;

        public override void Actualiser()
        {
            _pseudo.Text = C.Compte?.Pseudo ?? "";
            _gele.IsVisible = C.Gele;
            _gele.Text = C.Gele ? T.T("jouer.gele", C.MessageGel) : "";
            _email.IsVisible = C.EmailManquant;

            _cartes.Children.Clear();
            foreach (var p in C.Personnages)
            {
                bool choisi = C.PersonnageChoisi == p.Id;
                var carte = new Button
                {
                    Name = "Personnage" + p.Id,
                    Width = 170, Margin = new Thickness(0, 0, 12, 12),
                    Classes = { "secondaire" },
                    Content = Carte(p),
                };
                if (choisi) carte.BorderBrush = Th.Rouge;
                carte.Classes.Set("choisi", choisi);
                long id = p.Id;
                carte.Click += (_, _) => C.Choisir(id);
                carte.DoubleTapped += (_, _) => { C.Choisir(id); _ = C.Jouer(); };
                _cartes.Children.Add(carte);
            }
            _vide.IsVisible = C.Personnages.Count == 0;
            _vide.Text = T.T(C.PersonnagesCharges ? "jouer.aucun" : "jouer.chargement");
            Remplir(_message);
        }

        private Control Carte(Personnage p)
        {
            var initiale = new Border
            {
                Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Background = Th.Sang,
                BorderBrush = Th.Or, BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock
                {
                    Text = p.Nom.Length > 0 ? p.Nom.Substring(0, 1).ToUpperInvariant() : "",
                    FontFamily = Th.PoliceTitre, FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var pile = new StackPanel { Spacing = 6 };
            pile.Children.Add(initiale);
            pile.Children.Add(new TextBlock { Text = p.Nom, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = Th.PoliceTitre });
            pile.Children.Add(new TextBlock { Text = T.T("jouer.niveau", p.Niveau), HorizontalAlignment = HorizontalAlignment.Center, Classes = { "doux" }, FontSize = 12 });
            return pile;
        }
    }
}
