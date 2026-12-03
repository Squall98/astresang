using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Astresang.Launcher.Installation;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Le jeu est introuvable : les endroits regardés (<see cref="ChercheurClient"/>), « Choisir Dofus.exe… » et
    /// « Chercher à nouveau ». La première installation (paquet joueur, packs) prendra cette place avec DL-11.
    /// </summary>
    public sealed class EcranInstallation : EcranBase
    {
        private readonly StackPanel _essais;
        private readonly TextBlock _message;
        private readonly Func<System.Threading.Tasks.Task<string?>> _choisirFichier;

        public EcranInstallation(ControleurLanceur c, Theme th, Func<System.Threading.Tasks.Task<string?>> choisirFichier) : base(c, th)
        {
            _choisirFichier = choisirFichier;
            _essais = new StackPanel { Name = "EndroitsRegardes", Spacing = 4 };
            _message = LigneMessage("MessageInstallation");
            var boutons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            boutons.Children.Add(Bouton("installation.choisir", "primaire", Choisir, "BoutonChoisirJeuInstallation"));
            boutons.Children.Add(Bouton("installation.rechercher", "secondaire", () => C.RechercherLeJeu(), "BoutonRechercherInstallation"));

            var pile = new StackPanel { Spacing = 10 };
            pile.Children.Add(Texte("installation.texte"));
            pile.Children.Add(Texte("installation.cherche", "doux"));
            pile.Children.Add(_essais);
            pile.Children.Add(boutons);
            pile.Children.Add(_message);
            var p = Panneau("installation.titre", pile, "PanneauInstallation");
            p.MaxWidth = 720;
            p.HorizontalAlignment = HorizontalAlignment.Left;
            p.VerticalAlignment = VerticalAlignment.Top;
            Content = p;
        }

        public override EcranId Id => EcranId.Installation;

        private async void Choisir()
        {
            string? chemin = await _choisirFichier();
            if (!string.IsNullOrEmpty(chemin)) C.ChoisirLeJeu(chemin);
        }

        public override void Actualiser()
        {
            _essais.Children.Clear();
            foreach (var e in C.Recherche.Essais)
            {
                string source = T.T("installation.source." + Cle(e.Source));
                _essais.Children.Add(new TextBlock
                {
                    Text = $"{source} — {CheminLisible(e.Chemin)}",
                    Classes = { e.Valide ? "doux" : "erreur" },
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                });
            }
            Remplir(_message);
        }

        private static string Cle(SourceClient s) => s switch
        {
            SourceClient.Choix => "choix",
            SourceClient.ACote => "aCote",
            _ => "reglage",
        };
    }
}
