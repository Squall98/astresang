using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Installation
{
    /// <summary>
    /// Ce que l'écran dit d'une mise à jour (étape DL-08) : une phrase par phase, par issue et par motif, prises dans
    /// <c>textes-installation.fr.json</c> ; jamais le détail technique ni une adresse. Sans Avalonia : testable seul.
    /// </summary>
    public sealed class SuiviMiseAJour
    {
        public const string Fichier = "textes-installation.fr.json";

        public SuiviMiseAJour(TextesLanceur? textes = null)
            => T = textes ?? new TextesLanceur(FichierJson.Charger(Fichier), "fr");

        public TextesLanceur T { get; }

        public string Phase(ProgresDistribution p) => p.Phase switch
        {
            PhaseDistribution.Telechargement => T.T("maj.phase.Telechargement", Taille(p.Fait), Taille(p.Total), (int)Math.Floor(p.Fraction * 100)), // DL-18 : {2} = pourcentage
            PhaseDistribution.Verification => T.T("maj.phase.Verification", (int)Math.Round(p.Fraction * 100)),
            _ => T.T("maj.phase." + p.Phase),
        };

        public string Issue(IssueMiseAJour i) => T.T("maj.issue." + i.Issue);

        /// <summary>
        /// DL-08b : la panne dite au joueur avec le fichier et la cause (« Fichier … : le serveur des mises à jour a refusé
        /// la connexion (et 51 autres) »). Vide si la panne ne vise aucun fichier.
        /// </summary>
        public string Explication(IssueMiseAJour i)
        {
            if (i.Echecs.Count == 0) return "";
            EchecFichier premier = i.Echecs[0];
            string autres = i.Echecs.Count > 1 ? T.T("maj.echec.autres", i.Echecs.Count - 1) : "";
            return T.T("maj.echec.fichier", premier.Chemin, Cause(premier), autres);
        }

        /// <summary>La cause d'un essai raté, en phrase (clé <c>maj.cause.*</c>).</summary>
        public string Cause(EchecFichier e) => T.T("maj.cause." + e.Cause, e.CodeHttp);

        /// <summary>DL-08b : une ligne du journal pour un essai raté.</summary>
        public string LigneJournal(EchecFichier e)
            => T.T("maj.journal.echec", e.Chemin, e.Cause, e.Essai, e.Passe, e.Technique);

        /// <summary>DL-08b : la ligne du journal qui dit la panne finale (combien, lesquels, pourquoi).</summary>
        public string LigneJournalPanne(IssueMiseAJour i)
            => T.T("maj.journal.panne", i.Echecs.Count, string.Join(", ", i.Echecs.Take(20).Select(e => $"{e.Chemin} ({e.Cause})")));

        public string Motif(DistributionException e) => e.Motif == MotifsDistribution.Place
            ? Place(e.Besoin, e.Libre)
            : T.T("maj.motif." + e.Motif);

        public string Place(long besoin, long libre) => T.T("maj.motif.place", Taille(besoin), Taille(libre));

        /// <summary>La phrase de fin de « Réparer » ou « Installer les décors » (packs pas publiés compris).</summary>
        public string Fin(ResultatDistribution r, bool decors)
        {
            string phrase = decors ? T.T("maj.fin.decors")
                : r.RienAFaire ? T.T("maj.fin.rien")
                : T.T("maj.fin.repare", r.Telecharges + r.Copies);
            return r.Absents.Count > 0 ? phrase + " " + T.T("maj.fin.absents", string.Join(", ", r.Absents)) : phrase;
        }

        public string Taille(long octets) => octets switch
        {
            < 1024 => T.T("maj.unites.o", octets),
            < 1024 * 1024 => T.T("maj.unites.ko", octets / 1024.0),
            < 1024L * 1024 * 1024 => T.T("maj.unites.mo", octets / (1024.0 * 1024)),
            _ => T.T("maj.unites.go", octets / (1024.0 * 1024 * 1024)),
        };
    }

    /// <summary>
    /// Le petit panneau des mises à jour (C#, sans XAML, textes par clé) : la phrase de la phase, la barre, et
    /// « Réparer les fichiers » [S8.15, B4]. Il se pose dans l'écran Options ou au lancement (branchement hors zone
    /// DL-08 : noté pour le plan). Le travail tourne hors du fil de l'interface.
    /// </summary>
    public sealed class PanneauMiseAJour : UserControl
    {
        private readonly SuiviMiseAJour _suivi;
        private readonly TextBlock _ligne = new() { Name = "LigneMaj", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        private readonly ProgressBar _barre = new() { Name = "BarreMaj", Minimum = 0, Maximum = 1, Height = 6 };
        private readonly Button _reparer;
        private readonly Button? _decors;
        private readonly TimeSpan _intervalle;
        private CancellationTokenSource? _travail;

        /// <param name="decors">« Installer les décors choisis » (lot L01) ; null : pas de bouton.</param>
        /// <param name="avecTitre">Faux quand l'écran met lui-même le titre du panneau.</param>
        public PanneauMiseAJour(Func<IProgress<ProgresDistribution>, CancellationToken, Task<ResultatDistribution>> reparer, SuiviMiseAJour? suivi = null,
                                Func<IProgress<ProgresDistribution>, CancellationToken, Task<ResultatDistribution>>? decors = null, bool avecTitre = true)
        {
            _suivi = suivi ?? new SuiviMiseAJour();
            _intervalle = ReglagesDistribution.Charger().IntervalleProgression;
            _barre.IsVisible = false;
            _ligne.Text = _suivi.T.T("maj.explication");
            _reparer = new Button { Name = "BoutonReparer", Content = _suivi.T.T("maj.reparer"), Classes = { "secondaire" } };
            _reparer.Click += async (_, _) => await ReparerAsync(reparer);
            var boutons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _reparer } };
            if (decors != null)
            {
                _decors = new Button { Name = "BoutonInstallerDecors", Content = _suivi.T.T("maj.decors"), Classes = { "secondaire" } };
                _decors.Click += async (_, _) => await DecorsAsync(decors);
                boutons.Children.Add(_decors);
            }
            var pile = new StackPanel { Spacing = 8 };
            if (avecTitre) pile.Children.Add(new TextBlock { Text = _suivi.T.T("maj.titre"), Classes = { "titre-panneau" } });
            pile.Children.Add(_ligne);
            pile.Children.Add(_barre);
            pile.Children.Add(boutons);
            Content = pile;
        }

        public string Titre => _suivi.T.T("maj.titre");

        public string Ligne => _ligne.Text ?? "";

        /// <summary>Le launcher peut-il entretenir le jeu (ni lancement en cours, ni en jeu) et un pack est-il choisi ?</summary>
        public void Permettre(bool possible, bool packChoisi)
        {
            if (_travail != null) return;   // le bouton en cours sert à annuler
            _reparer.IsEnabled = possible;
            if (_decors != null) _decors.IsEnabled = possible && packChoisi;
        }

        public void Montrer(ProgresDistribution p)
        {
            _ligne.Text = _suivi.Phase(p);
            _barre.Value = p.Fraction;
        }

        public void Montrer(IssueMiseAJour i) => _ligne.Text = _suivi.Issue(i);

        public Task ReparerAsync(Func<IProgress<ProgresDistribution>, CancellationToken, Task<ResultatDistribution>> reparer)
            => Travailler(reparer, _reparer, "maj.reparer", decors: false);

        public Task DecorsAsync(Func<IProgress<ProgresDistribution>, CancellationToken, Task<ResultatDistribution>> installer)
            => Travailler(installer, _decors ?? _reparer, "maj.decors", decors: true);

        private async Task Travailler(Func<IProgress<ProgresDistribution>, CancellationToken, Task<ResultatDistribution>> faire,
                                      Button bouton, string cle, bool decors)
        {
            if (_travail != null) { _travail.Cancel(); return; }
            var travail = _travail = new CancellationTokenSource();
            bouton.Content = _suivi.T.T("maj.annuler");
            _barre.IsVisible = true;
            _barre.Value = 0;
            Button? autre = bouton == _reparer ? _decors : _reparer;
            bouton.IsEnabled = true;
            if (autre != null) autre.IsEnabled = false;
            // Au plus un affichage par intervalle (des milliers d'avis par seconde), et plus rien une fois fini.
            var progres = new ProgresPanneau(_intervalle, p => Dispatcher.UIThread.Post(() => { if (_travail == travail) Montrer(p); }));
            string fin;
            bool echec = true;
            try
            {
                ResultatDistribution r = await Task.Run(() => faire(progres, travail.Token));
                fin = _suivi.Fin(r, decors);
                echec = false;
            }
            catch (DistributionException e)
            {
                fin = e.Echecs.Count > 0
                    ? _suivi.Motif(e) + " " + _suivi.Explication(new IssueMiseAJour(IssuesMiseAJour.Panne, e.Motif) { Echecs = e.Echecs })
                    : _suivi.Motif(e);
            }
            catch (Astresang.Manifeste.ManifesteException) { fin = _suivi.T.T("maj.motif." + MotifsDistribution.Liste); }
            catch (OperationCanceledException) { fin = _suivi.T.T("maj.motif." + MotifsDistribution.Annule); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { fin = _suivi.T.T("maj.motif." + MotifsDistribution.Disque); }
            finally
            {
                _travail = null;
                travail.Dispose();
                bouton.Content = _suivi.T.T(cle);
                _barre.IsVisible = false;
                if (autre != null) autre.IsEnabled = true;
            }
            _ligne.Text = fin;
            _ligne.Classes.Set("erreur", echec);
        }

        private sealed class ProgresPanneau : IProgress<ProgresDistribution>
        {
            private readonly long _intervalleMs;
            private readonly Action<ProgresDistribution> _montrer;
            private readonly object _verrou = new();
            private PhaseDistribution? _phase;
            private long _dernier;

            public ProgresPanneau(TimeSpan intervalle, Action<ProgresDistribution> montrer)
            {
                _intervalleMs = (long)intervalle.TotalMilliseconds;
                _montrer = montrer;
            }

            public void Report(ProgresDistribution p)
            {
                lock (_verrou)
                {
                    long maintenant = Environment.TickCount64;
                    if (_phase == p.Phase && maintenant - _dernier < _intervalleMs) return;
                    _phase = p.Phase;
                    _dernier = maintenant;
                }
                _montrer(p);
            }
        }
    }
}
