using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les points d'accroche des missions de guilde pour les systèmes qui ne sont pas encore intégrés (étape D1b-282) :
    /// les Anomalies (D1b-273, D1b-274) et les Événements (D1b-272). Ces étapes n'ont qu'à appeler ou remplir ce qui est ici ;
    /// rien d'autre à toucher dans les missions.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><see cref="AnomalieDe"/> : (personnage, carte) → sous anomalie ? et le niveau du territoire. Lu à chaque combat
    /// gagné et à chaque objet obtenu. Par défaut : jamais sous anomalie.</item>
    /// <item><see cref="EtatsDe"/> : les états du personnage (critère <c>HS</c> : élixirs uchroniques 3383, 3384, 3385).
    /// Par défaut : aucun.</item>
    /// <item><see cref="GardienDAnomalieBattu"/> : à appeler quand un gardien d'anomalie tombe (une fois par personnage
    /// vainqueur).</item>
    /// <item><see cref="OuvrirEvenement"/> / <see cref="FermerEvenement"/> : un événement de l'officiel commence ou finit ;
    /// son numéro est celui du critère <c>Sc=…</c> des objectifs (945 Pwâk, 946 Nouvel an lunaire, 967 Halouine…). Ses
    /// missions (supercatégorie 6) s'ajoutent à la réserve de chaque guilde tant qu'il est ouvert. Gardé en base.</item>
    /// </list>
    /// Les commandes du staff <c>.missionsessai anomalie …</c> et <c>.missionsessai evenement …</c> s'en servent pour les essais.
    /// </remarks>
    public static class AccrochesMissionsGuilde
    {
        /// <summary>Sous anomalie et niveau du territoire, pour (personnage, carte) ; D1b-274 le remplace.</summary>
        public static Func<long, long, (bool SousAnomalie, int Niveau)> AnomalieDe { get; set; } = AnomalieDEssai;

        /// <summary>Les états du personnage (critère <c>HS</c>) ; D1b-274 ou les altérations le remplacent.</summary>
        public static Func<long, IReadOnlyCollection<int>> EtatsDe { get; set; } = EtatsDEssai;

        // ─── Essais du staff (tant que D1b-274 n'est pas là) ─────────────────────

        /// <summary>Anomalies posées par <c>.missionsessai anomalie zone</c> : sous-zone → niveau du territoire.</summary>
        private static readonly ConcurrentDictionary<int, int> _anomaliesDEssai = new();

        /// <summary>États posés par <c>.missionsessai anomalie etat</c> : personnage → états.</summary>
        private static readonly ConcurrentDictionary<long, HashSet<int>> _etatsDEssai = new();

        internal static void PoserAnomalieDEssai(int sousZone, int niveau)
        {
            if (niveau <= 0) _anomaliesDEssai.TryRemove(sousZone, out _);
            else _anomaliesDEssai[sousZone] = niveau;
        }

        internal static void PoserEtatDEssai(long personnage, int etat)
        {
            var set = _etatsDEssai.GetOrAdd(personnage, _ => new HashSet<int>());
            lock (set) { if (etat > 0) set.Add(etat); else set.Clear(); }
        }

        internal static void OublierLesEssais()
        {
            _anomaliesDEssai.Clear();
            _etatsDEssai.Clear();
        }

        private static (bool, int) AnomalieDEssai(long personnage, long carte)
        {
            if (_anomaliesDEssai.IsEmpty || carte == 0) return (false, 0);
            int sz = SousZoneDe(carte);
            return _anomaliesDEssai.TryGetValue(sz, out int n) ? (true, n) : (false, 0);
        }

        private static IReadOnlyCollection<int> EtatsDEssai(long personnage)
        {
            if (!_etatsDEssai.TryGetValue(personnage, out var set)) return Array.Empty<int>();
            lock (set) return set.ToList();
        }

        /// <summary>La sous-zone d'une carte (0 si inconnue ; les tests n'ont pas de base du monde).</summary>
        internal static Func<long, int> SousZoneDe { get; set; } = carte =>
        {
            try { return carte == 0 ? 0 : DatabaseManager.SubAreaOfMap(carte); }
            catch { return 0; }
        };

        // ─── Gardien d'anomalie ──────────────────────────────────────────────────

        /// <summary>
        /// Un gardien d'anomalie vient d'être battu par ce personnage (D1b-273 l'appelle à la fin du combat) : les objectifs
        /// « Vaincre un gardien d'anomalie » de sa guilde avancent (avec ses états, pour <c>HS=3385</c>).
        /// </summary>
        public static IReadOnlyList<ObjectifsMissionsGuilde.Avancee> GardienDAnomalieBattu(long personnage, long carte = 0, int niveau = 0)
        {
            var membre = GuildStore.MemberOf(personnage);
            if (membre == null) return Array.Empty<ObjectifsMissionsGuilde.Avancee>();
            var fait = new FaitMission
            {
                Genre = GenreFait.GardienAnomalie, Carte = carte, SousZone = SousZoneDe(carte), SousAnomalie = true,
                NiveauAnomalie = niveau, Etats = EtatsDe(personnage),
            };
            return ObjectifsMissionsGuilde.Compter(membre.GuildId, personnage, fait, "gardien d'anomalie");
        }

        // ─── Événements ──────────────────────────────────────────────────────────

        private static readonly ConcurrentDictionary<int, byte> _ouverts = new();
        private static int _lus;

        /// <summary>Après l'ouverture ou la fermeture d'un événement (rafraîchir les fenêtres).</summary>
        internal static event Action? EvenementsChanges;

        /// <summary>Vrai si l'événement de ce numéro (critère <c>Sc</c>) est ouvert.</summary>
        public static bool EvenementOuvert(int evenement)
        {
            Charger();
            return _ouverts.ContainsKey(evenement);
        }

        public static IReadOnlyList<int> EvenementsOuverts()
        {
            Charger();
            return _ouverts.Keys.OrderBy(x => x).ToList();
        }

        /// <summary>Un événement commence (D1b-272) : ses missions s'ajoutent à la réserve des guildes.</summary>
        public static void OuvrirEvenement(int evenement) => Changer(evenement, true);

        /// <summary>Un événement finit (D1b-272) : ses missions quittent la réserve (ce qui est fait reste payé).</summary>
        public static void FermerEvenement(int evenement) => Changer(evenement, false);

        private static void Changer(int evenement, bool ouvert)
        {
            if (evenement <= 0) return;
            Charger();
            bool change = ouvert ? _ouverts.TryAdd(evenement, 0) : _ouverts.TryRemove(evenement, out _);
            try
            {
                lock (MagasinMissionsGuilde.Verrou)
                {
                    using var c = MagasinMissionsGuilde.Ouvrir();
                    MagasinMissionsGuilde.EcrireEvenement(c, evenement, ouvert, ServiceMissionsGuilde.Maintenant);
                }
            }
            catch (Exception e) { Console.WriteLine($"[Missions] Événement {evenement} non noté en base : {e.Message}"); }
            if (!change) return;
            var d = ServiceMissionsGuilde.Donnees();
            int n = d.Missions.Values.Count(m => m.Supercategorie == FaitsMissionsGuilde.Evenements
                                                 && FaitsMissionsGuilde.EvenementsDe(d, m).Contains(evenement));
            Console.WriteLine($"[Missions] Événement {evenement} {(ouvert ? "ouvert" : "fermé")} : {n} mission(s) d'événement le citent.");
            EvenementsChanges?.Invoke();
        }

        /// <summary>Relit les événements ouverts en base (une fois ; les tests l'oublient).</summary>
        private static void Charger()
        {
            if (System.Threading.Interlocked.Exchange(ref _lus, 1) != 0) return;
            try
            {
                lock (MagasinMissionsGuilde.Verrou)
                {
                    using var c = MagasinMissionsGuilde.Ouvrir();
                    foreach (int e in MagasinMissionsGuilde.EvenementsOuverts(c)) _ouverts.TryAdd(e, 0);
                }
            }
            catch (Exception e) { Console.WriteLine($"[Missions] Événements ouverts non relus : {e.Message}"); }
        }

        /// <summary>Pour les tests : tout oublier (événements et essais), relire la base à la prochaine demande.</summary>
        internal static void Oublier()
        {
            _ouverts.Clear();
            System.Threading.Interlocked.Exchange(ref _lus, 0);
            OublierLesEssais();
            AnomalieDe = AnomalieDEssai;
            EtatsDe = EtatsDEssai;
        }
    }
}
