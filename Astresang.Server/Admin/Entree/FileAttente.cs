using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Comptes;

namespace Astresang.Server.Admin.Entree
{
    /// <summary>
    /// La file d'attente quand le serveur est plein (étape DP-32) [2.11] : premier arrivé, premier servi.
    ///
    /// Elle vit au point de contrôle de l'entrée (launcher et ticket de jeu), pas dans le jeu : le jeu a bien une
    /// fenêtre de file (« Vous êtes {0}/{1} dans la file d'attente. », <c>QueuePopup</c>), mais le message qui
    /// l'ouvre n'est pas trouvé (voir docs/entree-en-jeu.md). Le joueur refusé lit donc sa place dans la réponse
    /// du launcher, et la garde tant qu'il redemande avant <see cref="Garde"/> :
    /// <list type="bullet">
    /// <item>une place libre va au premier de la file ; celui qui arrive après passe derrière, même si une place est libre ;</item>
    /// <item>celui qui passe la garde quelques minutes (« réservée ») : le launcher demande deux fois (connexion,
    /// puis lancement), et sa place compte comme prise jusqu'à ce qu'il soit en jeu ou que la garde passe ;</item>
    /// <item>celui qui ne redemande plus pendant <see cref="Garde"/> perd sa place.</item>
    /// </list>
    /// Tout est en mémoire : un redémarrage du serveur vide la file (tout le monde est dehors de toute façon).
    /// </summary>
    public sealed class FileAttente
    {
        public const string MotifFile = "file-attente";

        /// <summary>La file du vrai serveur.</summary>
        public static FileAttente Actuelle { get; } = new();

        private readonly object _verrou = new();
        private readonly List<(long Compte, DateTime DernierEssai)> _file = new();
        private readonly Dictionary<long, DateTime> _reservees = new();

        /// <summary>Combien de temps une place est gardée (dans la file, ou réservée après son tour).</summary>
        public TimeSpan Garde { get; set; } = TimeSpan.FromMinutes(3);

        /// <summary>
        /// Le verdict pour un compte qui n'est pas du staff, quand il y a un plafond : null s'il entre, sinon
        /// sa place dans la file. <paramref name="enJeu"/> : les comptes qui ont un personnage en jeu.
        /// </summary>
        public VerdictEntree? Passer(long compte, IReadOnlyCollection<long> enJeu, long plafond, DateTime maintenant)
        {
            lock (_verrou)
            {
                Nettoyer(enJeu, maintenant);

                // Déjà en jeu : il revient (reconnexion), il ne prend pas de place de plus.
                if (enJeu.Contains(compte))
                {
                    Retirer(compte);
                    return null;
                }
                if (_reservees.ContainsKey(compte)) return null;

                long libres = plafond - enJeu.Count - _reservees.Count;
                int place = _file.FindIndex(x => x.Compte == compte);

                if (place < 0 && _file.Count == 0 && libres > 0)
                {
                    _reservees[compte] = maintenant;
                    return null;
                }
                if (place >= 0 && place < libres)
                {
                    _file.RemoveAt(place);
                    _reservees[compte] = maintenant;
                    Console.WriteLine($"[Entrée] File d'attente : le compte {compte} passe ({_file.Count} encore en attente).");
                    return null;
                }

                if (place < 0)
                {
                    _file.Add((compte, maintenant));
                    place = _file.Count - 1;
                    Console.WriteLine($"[Entrée] File d'attente : le compte {compte} attend, {place + 1}/{_file.Count}.");
                }
                else _file[place] = (compte, maintenant);

                return VerdictEntree.Non(MotifFile, Texte(place + 1, _file.Count, plafond, (int)Math.Round(Garde.TotalMinutes)));
            }
        }

        /// <summary>
        /// La phrase du refus : la place, le nombre en attente, et combien de temps elle est gardée
        /// (<c>datos\textes_entree.json</c>, DP-46 ; repli dans <see cref="TextesEntree"/>).
        /// </summary>
        public static string Texte(int place, int total, long plafond, int minutes, string? langue = null)
            => TextesEntree.GetEn(langue, TextesEntree.FileAttente,
                   TextesEntree.GetEn(langue, plafond > 1 ? TextesEntree.DesJoueurs : TextesEntree.UnJoueur, plafond),
                   place, total, Math.Max(1, minutes));

        /// <summary>
        /// La place d'un compte qui attend (DP-46) : 1 pour le premier, et combien attendent ; null s'il n'est pas dans
        /// la file (il est passé, sa place est réservée, ou il n'a jamais attendu). Ne garde pas la place : seul
        /// <see cref="Passer"/> le fait (le launcher redemande par la route de suivi).
        /// </summary>
        public (int Place, int Total)? PlaceDe(long compte)
        {
            lock (_verrou)
            {
                int i = _file.FindIndex(x => x.Compte == compte);
                return i < 0 ? null : (i + 1, _file.Count);
            }
        }

        /// <summary>Le joueur renonce (bouton « Quitter la file » du launcher) : il perd sa place ou sa réservation.</summary>
        public bool Quitter(long compte)
        {
            lock (_verrou)
            {
                bool etait = _file.Any(x => x.Compte == compte) || _reservees.ContainsKey(compte);
                Retirer(compte);
                if (etait) Console.WriteLine($"[Entrée] File d'attente : le compte {compte} quitte la file ({_file.Count} encore en attente).");
                return etait;
            }
        }

        /// <summary>Ce que le panel montre : qui attend, dans l'ordre, et combien de places sont réservées.</summary>
        public (IReadOnlyList<long> File, int Reservees) Etat(IReadOnlyCollection<long> enJeu, DateTime maintenant)
        {
            lock (_verrou)
            {
                Nettoyer(enJeu, maintenant);
                return (_file.Select(x => x.Compte).ToList(), _reservees.Count);
            }
        }

        /// <summary>Tout oublier (file coupée dans le panel, ou tests).</summary>
        public void Vider()
        {
            lock (_verrou)
            {
                _file.Clear();
                _reservees.Clear();
            }
        }

        private void Nettoyer(IReadOnlyCollection<long> enJeu, DateTime maintenant)
        {
            _file.RemoveAll(x => maintenant - x.DernierEssai > Garde);
            foreach (long c in _reservees.Where(x => enJeu.Contains(x.Key) || maintenant - x.Value > Garde).Select(x => x.Key).ToList())
                _reservees.Remove(c);
        }

        private void Retirer(long compte)
        {
            _file.RemoveAll(x => x.Compte == compte);
            _reservees.Remove(compte);
        }
    }
}
