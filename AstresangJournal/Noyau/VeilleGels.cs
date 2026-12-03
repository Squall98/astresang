using System;
using System.Threading;

namespace AstresangJournal.Noyau
{
    /// <summary>Ce que la veille a vu : le début d'un gel, ou sa fin.</summary>
    public sealed class Gel
    {
        public bool Fin;
        /// <summary>Dernière image avant le gel.</summary>
        public DateTime Debut;
        /// <summary>Durée sans image (au moment du constat pour un début, totale pour une fin).</summary>
        public double Secondes;
        /// <summary>Un chargement (scène, données lues d'un coup) a commencé juste avant ou pendant.</summary>
        public bool PendantChargement;
    }

    /// <summary>
    /// La veille des gels (cahier 11.3) : le fil du jeu note chaque image (<see cref="Battement"/>),
    /// un fil de veille demande toutes les 500 ms s'il y a plus de 5 s sans image (<see cref="Verifier"/>).
    /// </summary>
    /// <remarks>
    /// Sous Windows, Unity n'appelle plus <c>Update</c> quand la fenêtre n'a pas le focus (sauf
    /// <c>runInBackground</c>) : la veille est suspendue sans le focus, sinon chaque Alt+Tab serait
    /// un « gel ». Au retour du focus, l'horloge repart de là. Un gel n'est signalé qu'une fois ; sa
    /// fin (la première image d'après) donne la durée totale. Le fil de veille ne lit que des nombres :
    /// il ne touche jamais un objet IL2CPP ni Unity.
    /// </remarks>
    public sealed class VeilleGels
    {
        public static readonly TimeSpan SeuilParDefaut = TimeSpan.FromSeconds(5);

        private readonly TimeSpan _seuil;
        private long _derniereImage;     // ticks de DateTime
        private long _dernierChargement; // ticks
        private volatile bool _focus = true;
        private volatile bool _sansFocusAussi;
        private bool _enGel;
        private DateTime _debutGel;
        private bool _chargementGel;

        public VeilleGels(TimeSpan? seuil = null) { _seuil = seuil ?? SeuilParDefaut; }

        public TimeSpan Seuil => _seuil;

        /// <summary>Le jeu tourne même sans le focus (<c>Application.runInBackground</c>) : on veille quand même.</summary>
        public bool SansFocusAussi { get => _sansFocusAussi; set => _sansFocusAussi = value; }

        public bool AFocus => _focus;

        /// <summary>Une image est passée (fil du jeu).</summary>
        public void Battement(DateTime t) => Interlocked.Exchange(ref _derniereImage, t.Ticks);

        /// <summary>Un chargement commence (scène, données lues d'un coup) : un gel qui le suit est noté à part.</summary>
        public void Chargement(DateTime t) => Interlocked.Exchange(ref _dernierChargement, t.Ticks);

        /// <summary>La fenêtre gagne ou perd le focus (fil du jeu).</summary>
        public void Focus(bool focus, DateTime t)
        {
            if (focus && !_focus) Battement(t);
            _focus = focus;
        }

        /// <summary>Appelé par le fil de veille seulement. Renvoie un début ou une fin de gel, ou null.</summary>
        public Gel Verifier(DateTime maintenant)
        {
            long ticks = Interlocked.Read(ref _derniereImage);
            if (ticks == 0) return null; // pas encore de première image
            var derniere = new DateTime(ticks);

            if (_enGel)
            {
                if (derniere <= _debutGel) return null;
                _enGel = false;
                return new Gel { Fin = true, Debut = _debutGel, Secondes = (derniere - _debutGel).TotalSeconds, PendantChargement = _chargementGel };
            }

            if (!_focus && !_sansFocusAussi) return null;
            TimeSpan sans = maintenant - derniere;
            if (sans <= _seuil) return null;

            _enGel = true;
            _debutGel = derniere;
            var charge = new DateTime(Interlocked.Read(ref _dernierChargement));
            _chargementGel = charge >= derniere.AddSeconds(-2);
            return new Gel { Fin = false, Debut = derniere, Secondes = sans.TotalSeconds, PendantChargement = _chargementGel };
        }
    }
}
