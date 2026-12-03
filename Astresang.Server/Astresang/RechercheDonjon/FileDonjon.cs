using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// Ce qui attend dans la file : un joueur seul, ou un groupe entier inscrit par son chef
    /// (étape D1b-21, décisions IV.19, RF.42, V.7 et MA.22 : « comme Stasis »).
    /// </summary>
    public sealed class Inscrit
    {
        /// <summary>Les personnages, le chef du groupe en premier.</summary>
        public required IReadOnlyList<long> Joueurs { get; init; }

        /// <summary>Le groupe (<c>Parties</c>) inscrit en entier, ou 0 pour un joueur seul.</summary>
        public int Groupe { get; init; }

        /// <summary>Les donjons cochés (10 au plus).</summary>
        public required IReadOnlySet<int> Donjons { get; init; }

        /// <summary>Accepte de partir à deux (file Duo).</summary>
        public bool Duo { get; init; }

        /// <summary>Accepte de partir à quatre (file Équipe).</summary>
        public bool Equipe { get; init; }

        /// <summary>Depuis quand il attend : garde sa place quand un contrôle échoue sans lui.</summary>
        public DateTime Depuis { get; init; }

        public int Taille => Joueurs.Count;

        public bool Accepte(int taille) => taille == 2 ? Duo : taille == 4 && Equipe;
    }

    /// <summary>Un groupe trouvé : le contrôle de présence (60 s pour accepter).</summary>
    public sealed class Controle
    {
        public int Id { get; init; }
        public int Donjon { get; init; }
        public required IReadOnlyList<Inscrit> Unites { get; init; }
        public DateTime Echeance { get; init; }

        /// <summary>La réponse de chacun : null = pas encore répondu.</summary>
        public Dictionary<long, bool?> Reponses { get; } = new();

        public IEnumerable<long> Joueurs => Unites.SelectMany(u => u.Joueurs);
        public int Taille => Unites.Sum(u => u.Taille);
        public bool TousOntAccepte => Reponses.Values.All(r => r == true);
    }

    /// <summary>Pourquoi un groupe trouvé ne part pas.</summary>
    public enum CauseEchec
    {
        /// <summary>Quelqu'un a dit non : il est bloqué.</summary>
        Refus,
        /// <summary>Quelqu'un n'a pas répondu à temps : il est bloqué.</summary>
        Delai,
        /// <summary>Quelqu'un a quitté la file ou s'est déconnecté pendant le contrôle (pas de blocage).</summary>
        Depart,
        /// <summary>Au départ, quelqu'un n'a plus sa clef, son niveau… (pas de blocage).</summary>
        Acces,
    }

    /// <summary>Ce qui s'est passé, pour que le service le dise aux joueurs.</summary>
    public abstract record Evenement;

    /// <summary>Un groupe est trouvé : chacun doit accepter avant l'échéance.</summary>
    public sealed record GroupeTrouve(Controle Controle) : Evenement;

    /// <summary>Un joueur a répondu (les autres voient son choix).</summary>
    public sealed record ReponseDonnee(Controle Controle, long Joueur, bool Oui) : Evenement;

    /// <summary>Tout le monde a accepté : le service fait entrer le groupe.</summary>
    public sealed record GroupePret(Controle Controle) : Evenement;

    /// <summary>
    /// Le groupe ne part pas. <paramref name="Fautifs"/> sortent de la file (bloqués si
    /// <see cref="CauseEchec.Refus"/> ou <see cref="CauseEchec.Delai"/>) ; les autres y retournent, à leur place.
    /// </summary>
    public sealed record GroupeAnnule(Controle Controle, CauseEchec Cause, IReadOnlyList<long> Fautifs,
                                      IReadOnlyList<long> RetournentEnFile) : Evenement;

    /// <summary>
    /// La file de la recherche de donjon, sans réseau ni base : testable seule. Une seule instance
    /// pour le serveur (<see cref="ServiceRechercheDonjon"/>), protégée par son verrou.
    /// </summary>
    /// <remarks>
    /// Règles reprises de Stasis (MA.22, note de l'étape D1b-20) : files Duo (2) et Équipe (4)
    /// cumulables, « le premier groupe complet part » ; 60 s pour accepter ; un refus ou un silence
    /// bloque 10 min ; ceux qui ont accepté restent en file, à leur place ; un joueur en combat reste
    /// en file mais n'est pas choisi. Un groupe de 3 ne part qu'en Équipe, complété par la file (V.7).
    /// Au plus un groupe déjà formé par groupe trouvé (les autres sont des joueurs seuls) : fondre
    /// deux groupes en un seul n'est pas fait.
    /// </remarks>
    public sealed class FileDonjon
    {
        private readonly object _verrou = new();
        private readonly List<Inscrit> _attente = new();
        private readonly Dictionary<int, Controle> _controles = new();
        private readonly Dictionary<long, DateTime> _bloques = new();
        private int _prochainControle;

        /// <summary>Le temps pour accepter (60 s).</summary>
        public Func<TimeSpan> DelaiReponse { get; init; } = () => TimeSpan.FromSeconds(60);

        /// <summary>Le blocage après un refus ou un silence (10 min).</summary>
        public Func<TimeSpan> Blocage { get; init; } = () => TimeSpan.FromMinutes(10);

        /// <summary>Qui ne peut pas être choisi maintenant (en combat…). Sans réponse : tout le monde peut.</summary>
        public Func<long, bool> Occupe { get; init; } = _ => false;

        public int EnAttente { get { lock (_verrou) return _attente.Sum(u => u.Taille); } }

        public int ControlesEnCours { get { lock (_verrou) return _controles.Count; } }

        /// <summary>Jusqu'à quand ce joueur est bloqué, ou null.</summary>
        public DateTime? BloqueJusqua(long joueur, DateTime maintenant)
        {
            lock (_verrou)
            {
                if (!_bloques.TryGetValue(joueur, out var fin)) return null;
                if (fin > maintenant) return fin;
                _bloques.Remove(joueur);
                return null;
            }
        }

        /// <summary>Où en est ce joueur : en attente, dans un contrôle, ou nulle part.</summary>
        public (Inscrit? Attend, Controle? Controle) Ou(long joueur)
        {
            lock (_verrou)
            {
                var c = _controles.Values.FirstOrDefault(c => c.Reponses.ContainsKey(joueur));
                var u = c?.Unites.First(u => u.Joueurs.Contains(joueur)) ?? _attente.FirstOrDefault(u => u.Joueurs.Contains(joueur));
                return (u, c);
            }
        }

        /// <summary>Ceux qui attendent un donjon (pour les dire au joueur).</summary>
        public int AttendentPour(int donjon)
        {
            lock (_verrou) return _attente.Where(u => u.Donjons.Contains(donjon)).Sum(u => u.Taille);
        }

        /// <summary>
        /// Inscrit. Rend null si c'est fait, sinon pourquoi c'est refusé (texte pour le joueur).
        /// Les vérifications de niveau et de clef sont faites avant par le service.
        /// </summary>
        public string? Inscrire(Inscrit inscrit, DateTime maintenant)
        {
            if (inscrit.Joueurs.Count == 0 || inscrit.Joueurs.Count > 4) return "Un groupe de 1 à 4 joueurs seulement.";
            if (inscrit.Donjons.Count == 0) return "Choisis au moins un donjon.";
            bool duo = inscrit.Duo && inscrit.Taille <= 2;
            bool equipe = inscrit.Equipe;
            if (!duo && !equipe) return inscrit.Taille > 2
                ? "Vous êtes déjà plus de deux : seule la file Équipe (4 joueurs) vous complète."
                : "Choisis la file Duo, la file Équipe, ou les deux.";
            if (inscrit.Taille == 4 && !equipe) return "Vous êtes déjà quatre : entrez directement par le gardien.";

            lock (_verrou)
            {
                foreach (long j in inscrit.Joueurs)
                {
                    if (_attente.Any(u => u.Joueurs.Contains(j)) || _controles.Values.Any(c => c.Reponses.ContainsKey(j)))
                        return "Déjà en recherche de donjon.";
                    if (_bloques.TryGetValue(j, out var fin) && fin > maintenant)
                        return $"Recherche bloquée après un refus : encore {Reste(fin - maintenant)}.";
                }

                _attente.Add(new Inscrit
                {
                    Joueurs = inscrit.Joueurs.ToList(), Groupe = inscrit.Groupe, Donjons = new HashSet<int>(inscrit.Donjons),
                    Duo = duo, Equipe = equipe, Depuis = maintenant,
                });
                return null;
            }
        }

        /// <summary>
        /// Sort ce joueur de la file (et toute son inscription : son groupe avec lui). Pendant un
        /// contrôle, le groupe trouvé ne part pas et les autres retournent en file, sans blocage.
        /// </summary>
        public List<Evenement> Quitter(long joueur)
        {
            var evts = new List<Evenement>();
            lock (_verrou)
            {
                int i = _attente.FindIndex(u => u.Joueurs.Contains(joueur));
                if (i >= 0) { _attente.RemoveAt(i); return evts; }

                var c = _controles.Values.FirstOrDefault(c => c.Reponses.ContainsKey(joueur));
                if (c != null) evts.Add(Annuler(c, CauseEchec.Depart, new[] { joueur }, bloquer: false, DateTime.Now));
            }
            return evts;
        }

        /// <summary>La réponse d'un joueur au contrôle de présence.</summary>
        public List<Evenement> Repondre(long joueur, bool oui, DateTime maintenant)
        {
            var evts = new List<Evenement>();
            lock (_verrou)
            {
                var c = _controles.Values.FirstOrDefault(c => c.Reponses.ContainsKey(joueur));
                if (c == null || c.Reponses[joueur] != null) return evts;

                c.Reponses[joueur] = oui;
                evts.Add(new ReponseDonnee(c, joueur, oui));
                if (!oui)
                {
                    evts.Add(Annuler(c, CauseEchec.Refus, new[] { joueur }, bloquer: true, maintenant));
                }
                else if (c.TousOntAccepte)
                {
                    _controles.Remove(c.Id);
                    evts.Add(new GroupePret(c));
                }
            }
            return evts;
        }

        /// <summary>
        /// Au moment d'entrer, certains n'ont plus accès (clef perdue, niveau, déconnexion…) : ils
        /// sortent de la file sans blocage, les autres y retournent à leur place.
        /// </summary>
        public GroupeAnnule EchecAuDepart(Controle c, IReadOnlyList<long> fautifs)
        {
            lock (_verrou) return Annuler(c, CauseEchec.Acces, fautifs, bloquer: false, DateTime.Now);
        }

        /// <summary>Le tour de la file : échéances dépassées, puis nouveaux groupes.</summary>
        public List<Evenement> Tic(DateTime maintenant)
        {
            var evts = new List<Evenement>();
            lock (_verrou)
            {
                foreach (var c in _controles.Values.Where(c => c.Echeance <= maintenant).ToList())
                {
                    var silencieux = c.Reponses.Where(r => r.Value == null).Select(r => r.Key).ToList();
                    evts.Add(Annuler(c, CauseEchec.Delai, silencieux, bloquer: true, maintenant));
                }

                bool encore = true;
                while (encore)
                {
                    encore = false;
                    foreach (int donjon in DonjonsParAnciennete())
                    {
                        var c = Former(donjon, maintenant);
                        if (c == null) continue;
                        evts.Add(new GroupeTrouve(c));
                        encore = true;
                        break;
                    }
                }
            }
            return evts;
        }

        /// <summary>Oublie tout (tests, arrêt du serveur).</summary>
        public void Vider()
        {
            lock (_verrou) { _attente.Clear(); _controles.Clear(); _bloques.Clear(); }
        }

        // ─── Dedans ──────────────────────────────────────────────────────────────

        private IEnumerable<int> DonjonsParAnciennete()
            => _attente.OrderBy(u => u.Depuis).SelectMany(u => u.Donjons).Distinct().ToList();

        private Controle? Former(int donjon, DateTime maintenant)
        {
            var candidats = _attente
                .Where(u => u.Donjons.Contains(donjon) && !u.Joueurs.Any(Occupe))
                .OrderBy(u => u.Depuis)
                .ToList();

            foreach (int taille in new[] { 4, 2 })
            {
                var pris = new List<Inscrit>();
                int somme = 0;
                bool groupePris = false;
                foreach (var u in candidats)
                {
                    if (!u.Accepte(taille) || somme + u.Taille > taille) continue;
                    if (u.Groupe != 0 && groupePris) continue;
                    pris.Add(u);
                    somme += u.Taille;
                    groupePris |= u.Groupe != 0;
                    if (somme == taille) break;
                }
                if (somme != taille) continue;

                foreach (var u in pris) _attente.Remove(u);
                var c = new Controle
                {
                    Id = ++_prochainControle, Donjon = donjon, Unites = pris, Echeance = maintenant + DelaiReponse(),
                };
                foreach (long j in c.Joueurs) c.Reponses[j] = null;
                _controles[c.Id] = c;
                return c;
            }
            return null;
        }

        private GroupeAnnule Annuler(Controle c, CauseEchec cause, IEnumerable<long> fautifs, bool bloquer, DateTime maintenant)
        {
            _controles.Remove(c.Id);
            var lesFautifs = fautifs.ToList();
            var retour = new List<long>();
            foreach (var u in c.Unites)
            {
                // Une inscription dont un joueur est fautif sort en entier (un groupe ne part pas sans l'un des siens).
                if (u.Joueurs.Any(lesFautifs.Contains)) continue;
                _attente.Add(u);
                retour.AddRange(u.Joueurs);
            }
            if (bloquer)
                foreach (long j in lesFautifs) _bloques[j] = maintenant + Blocage();
            return new GroupeAnnule(c, cause, lesFautifs, retour);
        }

        /// <summary>« 9 min 12 s », « 45 s ».</summary>
        public static string Reste(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int min = (int)t.TotalMinutes;
            return min > 0 ? $"{min} min {t.Seconds:00} s" : $"{Math.Max(1, (int)Math.Ceiling(t.TotalSeconds))} s";
        }
    }
}
