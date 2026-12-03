using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Code de sécurité : le code à 6 chiffres reçu par e-mail (nouveau PC, nouvelle adresse, compte inactif) ou
    /// celui de l'application de double vérification. Contrat : <c>POST /api/lanceur/connexion/code</c>.
    /// </summary>
    public sealed class EcranCode : EcranBase
    {
        private readonly TextBlock _explication;
        private readonly TextBlock _validite;
        private readonly TextBox _code;
        private readonly Button _valider;
        private readonly TextBlock _message;

        public EcranCode(ControleurLanceur c, Theme th) : base(c, th)
        {
            _explication = new TextBlock { Name = "ExplicationCode", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            _validite = Texte("code.validite", "doux");
            _code = new TextBox { Name = "ChampCode", MaxLength = 64, Watermark = T.T("code.champ") };
            _code.KeyDown += (_, e) => { if (e.Key == Key.Enter) Envoyer(); };
            _valider = Bouton("code.valider", "primaire", Envoyer, "BoutonValiderCode");
            _valider.HorizontalAlignment = HorizontalAlignment.Stretch;
            var retour = Bouton("code.retour", "lien", () => C.RetourALaConnexion(), "BoutonRetourCode");
            _message = LigneMessage("MessageCode");

            var pile = new StackPanel { Spacing = 10 };
            pile.Children.Add(_explication);
            pile.Children.Add(_validite);
            pile.Children.Add(_code);
            pile.Children.Add(_valider);
            pile.Children.Add(retour);
            pile.Children.Add(_message);
            var p = Panneau("code.titre", pile, "PanneauCode");
            p.Width = 420;
            p.HorizontalAlignment = HorizontalAlignment.Left;
            p.VerticalAlignment = VerticalAlignment.Top;
            Content = p;
        }

        public override EcranId Id => EcranId.Code;

        public void Saisir(string code) => _code.Text = code;

        public void Envoyer() => _ = C.ValiderCode(_code.Text ?? "");

        public override void Actualiser()
        {
            bool deuxFa = C.RaisonDefi == Astresang.Launcher.ContratLanceur.Etat2fa;
            _explication.Text = deuxFa ? T.T("code.deuxFa")
                : T.A("code." + C.RaisonDefi) && C.RaisonDefi.Length > 0 ? T.T("code." + C.RaisonDefi) : T.T("code.email");
            _validite.IsVisible = !deuxFa;
            _valider.IsEnabled = !C.Occupe;
            Remplir(_message);
            if (C.Defi.Length == 0) _code.Text = "";
        }
    }
}
