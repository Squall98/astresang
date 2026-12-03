using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>
    /// Ce que partagent les écrans : le contrôleur, les textes, le thème et quelques briques (panneau de verre,
    /// texte par clé, bouton par clé). Un écran se construit une fois ; <see cref="Actualiser"/> remet à jour ce
    /// qui bouge (sans effacer ce que le joueur a tapé).
    /// </summary>
    public abstract class EcranBase : UserControl
    {
        protected EcranBase(ControleurLanceur controleur, Theme theme)
        {
            C = controleur;
            Th = theme;
            T = controleur.Textes;
        }

        protected ControleurLanceur C { get; }
        protected Theme Th { get; }
        protected TextesLanceur T { get; }

        public abstract EcranId Id { get; }

        /// <summary>Remet à jour l'écran depuis le contrôleur (appelé sur le fil de l'interface).</summary>
        public virtual void Actualiser() { }

        // ─── Briques ────────────────────────────────────────────────────────────────────────

        /// <summary>Un panneau de verre sombre, avec son titre doré en capitales (clé de texte).</summary>
        protected Border Panneau(string? cleTitre, Control contenu, string? nom = null)
            => PanneauTitre(cleTitre == null ? null : T.T(cleTitre), contenu, nom);

        /// <summary>
        /// Le même panneau avec un titre déjà traduit (DL-18 : « Le jeu ne se lance pas ? », dont le texte vient des textes
        /// des rapports, encadré comme les autres panneaux d'Options).
        /// </summary>
        protected Border PanneauTitre(string? titre, Control contenu, string? nom = null)
        {
            var pile = new StackPanel { Spacing = 10 };
            if (titre != null)
                pile.Children.Add(new TextBlock { Text = titre.ToUpperInvariant(), Classes = { "titre-panneau" } });
            pile.Children.Add(contenu);
            var b = new Border
            {
                Background = Th.Panneau,
                BorderBrush = Th.Bord,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 14),
                Child = pile,
            };
            if (nom != null) b.Name = nom;
            return b;
        }

        protected TextBlock Texte(string cle, params string[] classes)
        {
            var t = new TextBlock { Text = T.T(cle), TextWrapping = TextWrapping.Wrap };
            foreach (var c in classes) t.Classes.Add(c);
            return t;
        }

        protected Button Bouton(string cle, string classe, Action clic, string? nom = null)
        {
            var b = new Button { Content = T.T(cle), Classes = { classe } };
            if (nom != null) b.Name = nom;
            b.Click += (_, _) => clic();
            return b;
        }

        /// <summary>La ligne d'état sous un formulaire (or si erreur).</summary>
        protected TextBlock LigneMessage(string nom) => new() { Name = nom, TextWrapping = TextWrapping.Wrap, MinHeight = 18 };

        protected void Remplir(TextBlock ligne)
        {
            ligne.Text = C.Message;
            ligne.Classes.Set("erreur", C.MessageEstErreur);
        }

        /// <summary>
        /// Un chemin tel qu'on le montre : le dossier du profil Windows abrégé en <c>%USERPROFILE%</c> (plus court, et
        /// le nom de la session n'apparaît ni à l'écran ni sur une capture).
        /// </summary>
        public static string CheminLisible(string chemin)
        {
            string profil = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            return profil.Length > 0 && chemin.StartsWith(profil, System.StringComparison.OrdinalIgnoreCase)
                ? "%USERPROFILE%" + chemin.Substring(profil.Length) : chemin;
        }

        protected static Grid DeuxColonnes(Control gauche, Control droite, string largeurGauche = "*", string largeurDroite = "*")
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions($"{largeurGauche},24,{largeurDroite}") };
            Grid.SetColumn(gauche, 0);
            Grid.SetColumn(droite, 2);
            g.Children.Add(gauche);
            g.Children.Add(droite);
            return g;
        }

        protected Border Pastille(bool? vert)
            => new()
            {
                Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center,
                Background = vert == true ? Th.Vert : vert == false ? Th.Rouge : Th.TexteDoux,
            };
    }
}
