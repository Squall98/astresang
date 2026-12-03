using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Options
{
    /// <summary>
    /// Ce que les options changent à la fenêtre (étape DL-07), branché une fois par la fenêtre :
    /// <list type="bullet">
    /// <item>pendant le jeu : la fenêtre se réduit au lancement (option « réduire ») et revient quand le jeu se ferme ;
    /// la musique se met en pause et le fond animé s'arrête (rien ne tourne pour rien pendant la partie) ;</item>
    /// <item>le dernier personnage joué est présélectionné quand la liste arrive ;</item>
    /// <item>la musique suit l'option « son ».</item>
    /// </list>
    /// </summary>
    public sealed class ComportementFenetre : IDisposable
    {
        private readonly Window _fenetre;
        private readonly ControleurLanceur _c;
        private readonly OptionsJoueur _o;
        private readonly MusiqueLanceur _musique;
        private readonly Action<bool> _fondActif;
        private bool _enJeu;
        private int _jeuxLances;
        private bool _reduitParNous;
        private IReadOnlyList<Personnage>? _listeVue;

        public ComportementFenetre(Window fenetre, ControleurLanceur controleur, OptionsJoueur options, MusiqueLanceur musique, Action<bool> fondActif)
        {
            _fenetre = fenetre; _c = controleur; _o = options; _musique = musique; _fondActif = fondActif;
            _c.Change += SurChangement;
            _o.Change += SurOptions;
            SurOptions();
        }

        /// <summary>Vrai si la fenêtre a été réduite par le lancement (et reviendra à la fermeture du jeu).</summary>
        public bool ReduitParLeLancement => _reduitParNous;

        private void SurChangement()
        {
            // Étape D1b-207 : un 2e jeu (raccourci d'un autre compte) réduit aussi la fenêtre, revenue devant pour lui.
            bool nouveauJeu = _c.JeuxLances != _jeuxLances;
            _jeuxLances = _c.JeuxLances;
            if (_c.EnJeu != _enJeu || (nouveauJeu && _c.EnJeu))
            {
                _enJeu = _c.EnJeu;
                if (_enJeu)
                {
                    if (_o.PendantJeu == PendantLeJeu.Reduire && _fenetre.WindowState != WindowState.Minimized)
                    {
                        _fenetre.WindowState = WindowState.Minimized;
                        _reduitParNous = true;
                    }
                }
                else if (_reduitParNous)
                {
                    _reduitParNous = false;
                    _fenetre.WindowState = WindowState.Normal;
                    try { _fenetre.Activate(); } catch (Exception ex) { Console.WriteLine($"[Launcher] Fenêtre non ramenée devant : {ex.Message}"); }
                }
                SurOptions();
            }

            // Le dernier personnage joué, présélectionné une fois par liste reçue.
            if (_c.PersonnagesCharges && !ReferenceEquals(_listeVue, _c.Personnages))
            {
                _listeVue = _c.Personnages;
                // D1b-224 (L5) : un personnage qui n'existe plus n'est plus « le dernier joué ».
                if (_c.PersonnagesSurs) _o.OublierDernierSiAbsent(_c.Personnages.Select(p => p.Id));
                if (_o.DernierPersonnage is long dernier && _c.PersonnageChoisi != dernier && _c.Personnages.Any(p => p.Id == dernier))
                    _c.Choisir(dernier);
            }
        }

        private void SurOptions()
        {
            bool actif = !_enJeu;
            _fondActif(actif && _o.FondAnime);
            _musique.Jouer(actif && _o.Musique);
        }

        public void Dispose()
        {
            _c.Change -= SurChangement;
            _o.Change -= SurOptions;
            _musique.Dispose();
        }
    }

    /// <summary>
    /// La musique du launcher : le lecteur de l'ancienne fenêtre (<see cref="MusicPlayer"/>), créé seulement quand le
    /// joueur l'a demandée (créer le lecteur fait déjà sonner). Jamais de son si le profil ou les tests demandent le
    /// silence (<see cref="MusicPlayer.Muted"/>), ni hors de Windows, ni sans fichier (<c>son.musique</c>).
    /// </summary>
    public sealed class MusiqueLanceur : IDisposable
    {
        private readonly string _chemin;
        private MusicPlayer? _lecteur;

        public MusiqueLanceur(ReglagesLanceur reglages)
            => _chemin = Path.Combine(LauncherSkin.AssetsFolder, reglages.Texte("son.musique", "theme.mp3"));

        /// <summary>Vrai si la musique joue (pour les tests : toujours faux, ils sont en silence).</summary>
        public bool Joue => _lecteur?.Playing ?? false;

        public void Jouer(bool oui)
        {
            if (!oui) { _lecteur?.Pause(); return; }
            if (MusicPlayer.Muted || !OperatingSystem.IsWindows() || !File.Exists(_chemin)) return;
            try
            {
                _lecteur ??= new MusicPlayer(_chemin);
                if (_lecteur.Available && !_lecteur.Playing) _lecteur.Play();
            }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Musique non lancée : {ex.Message}"); }
        }

        public void Dispose()
        {
            _lecteur?.Dispose();
            _lecteur = null;
        }
    }
}
