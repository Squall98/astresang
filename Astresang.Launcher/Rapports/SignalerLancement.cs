using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Rapports
{
    /// <summary>Ce qu'a donné « Le jeu ne se lance pas ? » : la phrase à montrer, et le n° du brouillon s'il est parti.</summary>
    public sealed record ResultatSignalement(bool Ok, string Phrase, string Motif, long Id);

    /// <summary>
    /// « Signaler un bug » depuis le launcher (S8.16, étape DL-15) : pour « le jeu ne se lance pas ». Le même formulaire et
    /// la même base que la touche du jeu (route <c>v1/bugs/brouillon</c> de DL-04, source <c>launcher</c>, avec le jeton de
    /// ce PC) : versions du launcher, du client et du mod, le petit journal du launcher et la fin du dernier journal du jeu,
    /// <b>nettoyés</b> (nom d'utilisateur Windows et du PC retirés), le résumé de la dernière session. Le serveur ajoute
    /// compte et pseudo et relaie au panel ; l'adresse rendue (qui ne porte que la clé du brouillon) s'ouvre dans le
    /// navigateur, où le joueur remplit les 4 champs.
    /// </summary>
    public sealed class SignalerLancement
    {
        private readonly EnvoiRapports _envoi;
        private readonly TextesLanceur _t;
        private readonly NettoyageRapport _n;
        private readonly JournalLanceur _journal;

        public SignalerLancement(EnvoiRapports? envoi = null, TextesLanceur? textes = null, NettoyageRapport? nettoyage = null, JournalLanceur? journal = null)
        {
            _envoi = envoi ?? new EnvoiRapports();
            _t = textes ?? ReglagesRapports.Textes();
            _n = nettoyage ?? new NettoyageRapport();
            _journal = journal ?? JournalLanceur.Actuel;
        }

        public TextesLanceur Textes => _t;

        /// <summary>Ouvre une adresse dans le navigateur par défaut (remplaçable pour les tests).</summary>
        public Func<string, bool> Ouvrir { get; init; } = OuvrirNavigateur;

        public string VersionLauncher { get; init; } = VersionMinimale.DuLauncher();

        public Func<DateTimeOffset> Horloge { get; init; } = () => DateTimeOffset.Now;

        /// <summary>Le corps du brouillon (sans le jeton) : versions, journaux nettoyés, résumé de la dernière session.</summary>
        public Dictionary<string, object?> Corps(string? cheminJeu, string langue)
        {
            var r = _envoi.Reglages;
            SessionJeu? s = string.IsNullOrEmpty(cheminJeu) ? null : LecteurJournal.Derniere(LecteurJournal.Dossier(cheminJeu, r));
            var lecture = LecteurJournal.Lire(s, r);

            var journal = new StringBuilder();
            foreach (string l in _journal.Dernieres(r.LignesLanceurEnvoyees)) journal.Append(_n.Nettoyer(l)).Append('\n');
            if (lecture.Session != null)
            {
                journal.Append(_t.T("rapports.signaler.separateur", lecture.Session.Nom)).Append('\n');
                journal.Append(FichePlantage.Journal(lecture, r, _t, _n));
            }

            var corps = new Dictionary<string, object?>
            {
                ["versionLauncher"] = VersionLauncher,
                ["langue"] = langue,
                ["heureJeu"] = Horloge().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["journal"] = journal.ToString().TrimEnd('\n'),
            };
            if (s != null)
            {
                corps["versionClient"] = s.VersionClient;
                corps["versionMod"] = s.VersionMod();
                corps["resume"] = s.Resume;
            }
            return corps;
        }

        /// <summary>Envoie le brouillon et ouvre le formulaire. Jamais d'exception : la phrase dit ce qui s'est passé.</summary>
        public async Task<ResultatSignalement> EnvoyerAsync(string jeton, string appareil, string? cheminJeu, string langue = "fr", CancellationToken annuler = default)
        {
            try
            {
                var corps = await Task.Run(() => Corps(cheminJeu, langue), annuler).ConfigureAwait(false);
                var rep = await _envoi.EnvoyerAsync(_envoi.Reglages.RouteBrouillon, corps, jeton, appareil, annuler).ConfigureAwait(false);
                if (!rep.Ok)
                {
                    string motif = !rep.Arrivee ? ContratLanceur.MotifInjoignable : rep.Motif;
                    _journal.Noter($"[Rapports] « Signaler » du launcher refusé ({motif}).");
                    return new ResultatSignalement(false, PhraseDuMotif(motif), motif, 0);
                }
                long id = rep.Nombre("id");
                string adresse = rep.Texte("adresse");
                if (!AdresseOuvrable(adresse) || !Ouvrir(adresse))
                    return new ResultatSignalement(false, _t.T("rapports.signaler.adresse"), "adresse", id);
                _journal.Noter($"[Rapports] « Signaler » du launcher : brouillon n° {id} ouvert dans le navigateur.");
                return new ResultatSignalement(true, _t.T("rapports.signaler.ouvert"), "", id);
            }
            catch (OperationCanceledException) { return new ResultatSignalement(false, PhraseDuMotif("autre"), "annule", 0); }
        }

        public string PhraseDuMotif(string motif)
        {
            string cle = "rapports.motif." + (motif is "session" or "limite" or "coupe" or "panel" ? motif
                : motif == ContratLanceur.MotifInjoignable ? "injoignable" : "autre");
            return _t.T(cle);
        }

        /// <summary>
        /// Une adresse que le launcher accepte d'ouvrir : http(s), sans requête, ancre ni identifiants, et qui finit par
        /// <c>/bugs/brouillon/&lt;clé&gt;</c> (elle ne porte que la clé du brouillon, S8.16).
        /// </summary>
        public static bool AdresseOuvrable(string adresse)
        {
            if (!Uri.TryCreate(adresse, UriKind.Absolute, out var u)) return false;
            if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return false;
            if (u.Query.Length > 0 || u.Fragment.Length > 0 || u.UserInfo.Length > 0) return false;
            int i = u.AbsolutePath.LastIndexOf("/bugs/brouillon/", StringComparison.Ordinal);
            if (i < 0) return false;
            string cle = u.AbsolutePath.Substring(i + "/bugs/brouillon/".Length);
            return cle.Length >= 8 && cle.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '%');
        }

        private static bool OuvrirNavigateur(string adresse)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(adresse) { UseShellExecute = true });
                return true;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
        }
    }

    /// <summary>
    /// Le bouton « Le jeu ne se lance pas ? » (C#, sans XAML, textes par clé) : titre, explication, bouton, phrase du
    /// résultat. Il se pose dans l'écran Options ou sous « Jouer » quand le lancement a échoué (branchement hors zone
    /// DL-15 : noté pour le plan). L'envoi tourne hors du fil de l'interface.
    /// </summary>
    public sealed class PanneauSignaler : UserControl
    {
        private readonly TextesLanceur _t;
        private readonly Button _bouton;
        private readonly TextBlock _ligne = new() { Name = "LigneSignaler", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        private bool _enCours;

        /// <param name="avecTitre">
        /// Faux (DL-18, défaut n° 9 de la recette DL-17) : le titre n'est pas posé ici, l'écran qui l'accueille le met dans le
        /// cadre de ses panneaux (<see cref="Titre"/>).
        /// </param>
        public PanneauSignaler(Func<CancellationToken, Task<ResultatSignalement>> envoyer, TextesLanceur? textes = null, bool avecTitre = true)
        {
            _t = textes ?? ReglagesRapports.Textes();
            _bouton = new Button { Name = "BoutonSignaler", Content = _t.T("rapports.signaler.bouton") };
            _bouton.Click += async (_, _) => await SignalerAsync(envoyer);
            var pile = new StackPanel { Spacing = 8 };
            if (avecTitre) pile.Children.Add(new TextBlock { Text = Titre, Classes = { "titre-panneau" } });
            pile.Children.Add(new TextBlock { Text = _t.T("rapports.signaler.explication"), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            pile.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _bouton } });
            pile.Children.Add(_ligne);
            Content = pile;
        }

        /// <summary>Le titre du panneau (« Le jeu ne se lance pas ? »).</summary>
        public string Titre => _t.T("rapports.signaler.titre");

        public string Ligne => _ligne.Text ?? "";

        public async Task SignalerAsync(Func<CancellationToken, Task<ResultatSignalement>> envoyer)
        {
            if (_enCours) return;
            _enCours = true;
            _bouton.IsEnabled = false;
            _ligne.Text = _t.T("rapports.signaler.envoi");
            try
            {
                var r = await Task.Run(() => envoyer(CancellationToken.None));
                await Dispatcher.UIThread.InvokeAsync(() => _ligne.Text = r.Phrase);
            }
            finally
            {
                _enCours = false;
                await Dispatcher.UIThread.InvokeAsync(() => _bouton.IsEnabled = true);
            }
        }
    }
}
