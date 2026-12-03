using System;
using System.Collections.Generic;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Regroupe les erreurs qui se répètent (cahier 11.3) : la première est écrite, les suivantes
    /// sont comptées, puis une ligne « (x37 depuis 16:45:50) » dit combien il y en a eu en tout
    /// depuis la première. Sinon le chat qui se reconnecte en boucle remplit le fichier.
    /// </summary>
    /// <remarks>
    /// Vu en vrai le 25/10/2026 : la boucle du chat alterne deux erreurs (« chat : Unable to write »
    /// puis « SpinConnection : Failed to send »). Plusieurs séries restent donc ouvertes en même
    /// temps (<see cref="SeriesMax"/> au plus) : une erreur déjà vue depuis moins de
    /// <see cref="Intervalle"/> est comptée, même si d'autres lignes sont passées entre-temps. Une
    /// série se ferme après un intervalle sans répétition, en écrivant son compte ; une longue
    /// série écrit son compte cumulé au plus une fois par intervalle (pour compter, on garde le
    /// dernier). Utilisé par le seul fil d'écriture : pas de verrou.
    /// </remarks>
    public sealed class Regroupeur
    {
        public const int SeriesMax = 8;

        private sealed class Serie
        {
            public Entree Premiere;
            public int Total;          // entrées de la série, première comprise
            public int Ecrites;        // total au moment de la dernière ligne écrite
            public DateTime Derniere;
            public DateTime DernierCompte;
        }

        private readonly TimeSpan _intervalle;
        private readonly List<Serie> _series = new List<Serie>();

        public Regroupeur() : this(TimeSpan.FromSeconds(10)) { }

        public Regroupeur(TimeSpan intervalle) { _intervalle = intervalle; }

        public TimeSpan Intervalle => _intervalle;

        /// <summary>La dernière entrée donnée à <see cref="Ajouter"/> a rejoint une série (aucune ligne à elle).</summary>
        public bool DerniereRegroupee { get; private set; }

        /// <summary>Les lignes à écrire tout de suite pour cette entrée.</summary>
        public IEnumerable<string> Ajouter(Entree e)
        {
            var sortie = new List<string>(2);
            DerniereRegroupee = false;
            Fermer(sortie, e.Heure, false);

            if (e.Cle != null)
            {
                Serie s = _series.Find(x => x.Premiere.Cle == e.Cle);
                if (s != null)
                {
                    s.Total++;
                    s.Derniere = e.Heure;
                    DerniereRegroupee = true;
                    if (e.Heure - s.DernierCompte >= _intervalle) EcrireCompte(s, sortie);
                    return sortie;
                }
            }

            sortie.Add(Format.Ligne(e));
            if (e.Pile != null)
                foreach (string f in e.Pile) sortie.Add(Format.LignePile(f));

            if (e.Cle != null)
            {
                _series.Add(new Serie { Premiere = e, Total = 1, Ecrites = 1, Derniere = e.Heure, DernierCompte = e.Heure });
                if (_series.Count > SeriesMax)
                {
                    EcrireCompte(_series[0], sortie);
                    _series.RemoveAt(0);
                }
            }
            return sortie;
        }

        /// <summary>
        /// Appelé à chaque passage du fil d'écriture : les séries sans répétition depuis
        /// l'intervalle (ou toutes si <paramref name="tout"/>) écrivent leur compte et se ferment ;
        /// les longues séries écrivent leur compte cumulé.
        /// </summary>
        public IEnumerable<string> Vider(DateTime maintenant, bool tout)
        {
            var sortie = new List<string>(1);
            Fermer(sortie, maintenant, tout);
            foreach (Serie s in _series)
                if (maintenant - s.DernierCompte >= _intervalle) EcrireCompte(s, sortie);
            return sortie;
        }

        private void Fermer(List<string> sortie, DateTime maintenant, bool tout)
        {
            for (int i = 0; i < _series.Count; i++)
            {
                Serie s = _series[i];
                if (!tout && maintenant - s.Derniere < _intervalle) continue;
                EcrireCompte(s, sortie);
                _series.RemoveAt(i--);
            }
        }

        private void EcrireCompte(Serie s, List<string> sortie)
        {
            if (s.Total <= s.Ecrites) return;
            Entree p = s.Premiere;
            sortie.Add(Format.Ligne(s.Derniere, p.Niveau, p.Categorie,
                $"{p.Texte} (x{s.Total} depuis {p.Heure:HH:mm:ss})", p.Carte));
            s.Ecrites = s.Total;
            s.DernierCompte = s.Derniere;
        }
    }
}
