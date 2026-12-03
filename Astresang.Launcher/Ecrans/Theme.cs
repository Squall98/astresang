using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// L'habillage du look A « L'Affiche » (maquette DL-01, choisi le 25/10) aux couleurs S3.9 : rouge éclipse
    /// et or sur fond d'ombre, panneaux de verre sombre, gros bouton rouge « Jouer ». Couleurs et polices lues
    /// dans <c>reglages-lanceur.json</c> (section <c>theme</c>), repli dans le code.
    /// </summary>
    public sealed class Theme
    {
        public Theme(ReglagesLanceur r)
        {
            Rouge = Pinceau(r.Couleur("rouge", "#FF3B1F"));
            RougeFonce = Pinceau(r.Couleur("rouge_fonce", "#C4200C"));
            Or = Pinceau(r.Couleur("or", "#FFB347"));
            Sang = Pinceau(r.Couleur("sang", "#5C0F06"));
            Ombre = Pinceau(r.Couleur("ombre", "#0A0303"));
            Texte = Pinceau(r.Couleur("texte", "#F1E6DE"));
            TexteDoux = Pinceau(r.Couleur("texte_doux", "#B9A79C"));
            Panneau = Pinceau(r.Couleur("panneau", "#C2140707"));
            PanneauClair = Pinceau(r.Couleur("panneau_clair", "#1FFFFFFF"));
            Bord = Pinceau(r.Couleur("bord", "#40FFB347"));
            Vert = Pinceau(r.Couleur("vert", "#3DDC84"));
            PoliceTitre = new FontFamily(r.PoliceTitre);
            PoliceTexte = new FontFamily(r.PoliceTexte);
        }

        public ISolidColorBrush Rouge { get; }
        public ISolidColorBrush RougeFonce { get; }
        public ISolidColorBrush Or { get; }
        public ISolidColorBrush Sang { get; }
        public ISolidColorBrush Ombre { get; }
        public ISolidColorBrush Texte { get; }
        public ISolidColorBrush TexteDoux { get; }
        public ISolidColorBrush Panneau { get; }
        public ISolidColorBrush PanneauClair { get; }
        public ISolidColorBrush Bord { get; }
        public ISolidColorBrush Vert { get; }
        public FontFamily PoliceTitre { get; }
        public FontFamily PoliceTexte { get; }

        /// <summary>Une couleur « #RRGGBB » ou « #AARRGGBB » ; une couleur illisible donne le texte (jamais d'exception).</summary>
        public static ISolidColorBrush Pinceau(string couleur)
            => Color.TryParse(couleur, out var c) ? new SolidColorBrush(c) : new SolidColorBrush(Colors.White);

        // ─── Les styles (classes posées par les écrans) ─────────────────────────────────────

        public Styles Styles()
        {
            var s = new Styles();

            s.Add(Pour<TextBlock>(x => x.OfType<TextBlock>(), (TextBlock.ForegroundProperty, Texte), (TextBlock.FontFamilyProperty, PoliceTexte)));
            s.Add(Pour<TextBlock>(x => x.OfType<TextBlock>().Class("doux"), (TextBlock.ForegroundProperty, TexteDoux)));
            s.Add(Pour<TextBlock>(x => x.OfType<TextBlock>().Class("titre-panneau"),
                (TextBlock.ForegroundProperty, Or), (TextBlock.FontFamilyProperty, PoliceTitre), (TextBlock.FontSizeProperty, 13.0),
                (TextBlock.FontWeightProperty, FontWeight.Bold)));
            s.Add(Pour<TextBlock>(x => x.OfType<TextBlock>().Class("grand-titre"),
                (TextBlock.FontFamilyProperty, PoliceTitre), (TextBlock.FontSizeProperty, 30.0), (TextBlock.FontWeightProperty, FontWeight.Bold)));
            s.Add(Pour<TextBlock>(x => x.OfType<TextBlock>().Class("sur-titre"),
                (TextBlock.ForegroundProperty, Rouge), (TextBlock.FontSizeProperty, 11.0), (TextBlock.FontWeightProperty, FontWeight.Bold)));
            s.Add(Pour<TextBlock>(x => x.OfType<TextBlock>().Class("erreur"), (TextBlock.ForegroundProperty, Or)));

            // Boutons : fond porté par le ContentPresenter du modèle Fluent.
            AjouterBouton(s, "primaire", Rouge, RougeFonce, Texte, Brushes.Transparent);
            AjouterBouton(s, "secondaire", PanneauClair, Sang, Texte, Bord);
            AjouterBouton(s, "onglet", Brushes.Transparent, PanneauClair, TexteDoux, Brushes.Transparent);
            AjouterBouton(s, "lien", Brushes.Transparent, Brushes.Transparent, Or, Brushes.Transparent);
            s.Add(Pour<Button>(x => x.OfType<Button>().Class("onglet").Class("actif"), (Button.ForegroundProperty, Texte)));
            s.Add(Pour<ContentPresenter>(x => x.OfType<Button>().Class("onglet").Class("actif").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BorderBrushProperty, Rouge), (ContentPresenter.BorderThicknessProperty, new Thickness(0, 0, 0, 2))));
            s.Add(Pour<ContentPresenter>(x => x.OfType<Button>().Class("choisi").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BorderBrushProperty, Rouge), (ContentPresenter.BorderThicknessProperty, new Thickness(2))));
            s.Add(Pour<Button>(x => x.OfType<Button>().Class("jouer"),
                (Button.FontFamilyProperty, PoliceTitre), (Button.FontSizeProperty, 24.0), (Button.FontWeightProperty, FontWeight.Bold),
                (Button.MinWidthProperty, 200.0), (Button.MinHeightProperty, 52.0)));

            s.Add(Pour<TextBox>(x => x.OfType<TextBox>(),
                (TextBox.ForegroundProperty, Texte), (TextBox.FontFamilyProperty, PoliceTexte)));
            s.Add(Pour<CheckBox>(x => x.OfType<CheckBox>(), (CheckBox.ForegroundProperty, Texte)));
            return s;
        }

        private void AjouterBouton(Styles s, string classe, IBrush fond, IBrush survol, IBrush texte, IBrush bord)
        {
            s.Add(Pour<Button>(x => x.OfType<Button>().Class(classe),
                (Button.ForegroundProperty, texte), (Button.FontFamilyProperty, PoliceTexte), (Button.CursorProperty, new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)),
                (Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center), (Button.PaddingProperty, new Thickness(14, 8))));
            s.Add(Pour<ContentPresenter>(x => x.OfType<Button>().Class(classe).Template().OfType<ContentPresenter>(),
                (ContentPresenter.BackgroundProperty, fond), (ContentPresenter.BorderBrushProperty, bord),
                (ContentPresenter.BorderThicknessProperty, new Thickness(1)), (ContentPresenter.CornerRadiusProperty, new CornerRadius(8)),
                (ContentPresenter.ForegroundProperty, texte)));
            s.Add(Pour<ContentPresenter>(x => x.OfType<Button>().Class(classe).Class(":pointerover").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BackgroundProperty, survol), (ContentPresenter.ForegroundProperty, texte), (ContentPresenter.BorderBrushProperty, bord)));
            s.Add(Pour<ContentPresenter>(x => x.OfType<Button>().Class(classe).Class(":disabled").Template().OfType<ContentPresenter>(),
                (ContentPresenter.OpacityProperty, 0.45), (ContentPresenter.BackgroundProperty, fond)));
        }

        private static Style Pour<T>(Func<Selector?, Selector> selecteur, params (AvaloniaProperty Propriete, object Valeur)[] valeurs)
        {
            var style = new Style(selecteur);
            foreach (var (p, v) in valeurs) style.Setters.Add(new Setter(p, v));
            return style;
        }
    }
}
