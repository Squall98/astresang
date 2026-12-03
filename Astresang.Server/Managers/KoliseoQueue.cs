using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// La cola del koliseo: quién está esperando, a qué modalidad, con qué cota y con qué grupo.
    /// </summary>
    /// <remarks>
    /// Una cola por modalidad, porque quien se apunta a 3 contra 3 no vale para llenar un 1 contra 1.
    ///
    /// Es estático por lo mismo que <see cref="Duels"/>: la cola cruza tantas conexiones como jugadores
    /// tenga, y guardarla en una sesión la dejaría invisible para las demás.
    ///
    /// <b>Étape D1b-279 : appariement par cote.</b> Avant, les premiers arrivés partaient ensemble, quelle que
    /// soit leur cote. Maintenant :
    /// <list type="bullet">
    /// <item>chacun entre avec sa cote du mode (fournie par les ligues, <see cref="Cote"/>) et son groupe ;</item>
    /// <item>un groupe (invité et accepté avant de s'inscrire) est un <b>bloc</b> : ses membres partent
    ///       ensemble, dans le même camp ;</item>
    /// <item>le plus ancien bloc donne le ton : on ne prend avec lui que des blocs dont la cote moyenne est à
    ///       moins de <see cref="EcartDepart"/> de la sienne ; l'écart permis grandit de <see cref="EcartParMinute"/>
    ///       par minute d'attente, et disparaît après <see cref="AttenteMax"/> secondes (personne n'attend
    ///       indéfiniment) ;</item>
    /// <item>les camps sont faits pour que les cotes moyennes soient les plus proches ; à égalité, l'ordre
    ///       d'arrivée (les premiers en bleu).</item>
    /// </list>
    /// Les valeurs de départ sont supposées (le client ne dit rien de l'appariement) et se règlent sans code
    /// (réglages <c>ligues.ecart_*</c>, posés par le module des ligues).
    /// </remarks>
    public static class KoliseoQueue
    {
        /// <summary>Quién espera, en qué modalidad y desde cuándo.</summary>
        public sealed class Waiting
        {
            public long CharacterId { get; init; }
            public int Mode { get; init; }
            /// <summary>La cote du mode à l'inscription (D1b-279).</summary>
            public int Rating { get; init; }
            /// <summary>Le groupe (0 : seul).</summary>
            public int Party { get; init; }
            public DateTime Since { get; init; }
            /// <summary>Ordre d'arrivée, pour départager.</summary>
            public long Order { get; init; }
        }

        /// <summary>La cote d'un personnage dans un mode (indice lsg 0..3) ; null : tout le monde à égalité.</summary>
        public static Func<long, int, int>? Cote { get; set; }

        /// <summary>L'heure ; remplacée dans les tests.</summary>
        public static Func<DateTime> Maintenant { get; set; } = () => DateTime.UtcNow;

        /// <summary>Écart de cote permis au départ (supposé).</summary>
        public static int EcartDepart { get; set; } = 200;

        /// <summary>Ce que l'écart permis gagne par minute d'attente du plus ancien (supposé).</summary>
        public static int EcartParMinute { get; set; } = 100;

        /// <summary>Après ce temps d'attente (secondes), plus de limite d'écart ; 0 : jamais.</summary>
        public static int AttenteMax { get; set; } = 600;

        private static readonly object _candado = new object();
        private static readonly Dictionary<int, List<Waiting>> _porModalidad = new();
        private static long _orden;

        public static int Count
        {
            get
            {
                lock (_candado)
                {
                    int total = 0;
                    foreach (var cola in _porModalidad.Values) total += cola.Count;
                    return total;
                }
            }
        }

        public static int CountIn(int mode)
        {
            lock (_candado)
                return _porModalidad.TryGetValue(mode, out var cola) ? cola.Count : 0;
        }

        /// <summary>Les modes qui ont quelqu'un en attente (pour réessayer l'appariement).</summary>
        public static List<int> ModesWaiting()
        {
            lock (_candado) return _porModalidad.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).ToList();
        }

        /// <summary>Une copie de la file d'un mode (journal, tests).</summary>
        public static List<Waiting> Snapshot(int mode)
        {
            lock (_candado) return _porModalidad.TryGetValue(mode, out var cola) ? new List<Waiting>(cola) : new List<Waiting>();
        }

        /// <summary>Si este personaje ya está esperando en alguna.</summary>
        public static bool Waits(long characterId)
        {
            lock (_candado)
            {
                foreach (var cola in _porModalidad.Values)
                    foreach (var uno in cola)
                        if (uno.CharacterId == characterId) return true;
                return false;
            }
        }

        /// <summary>Apunta a alguien. Devuelve false si ya estaba o la modalidad no existe.</summary>
        /// <param name="party">Son groupe ; null : celui de <see cref="Parties"/> s'il en a un.</param>
        public static bool Enrol(long characterId, int mode, int? party = null)
        {
            if (characterId == 0) return false;

            int groupe = party ?? (Parties.IsInParty(characterId) ? Parties.Of(characterId)?.Id ?? 0 : 0);
            int cote = 0;
            try { cote = Cote?.Invoke(characterId, mode) ?? 0; }
            catch (Exception ex) { Console.WriteLine($"[Kolizéum] Cote de {characterId} illisible : {ex.Message}"); }

            lock (_candado)
            {
                foreach (var cola in _porModalidad.Values)
                    foreach (var uno in cola)
                        if (uno.CharacterId == characterId) return false;

                if (!_porModalidad.TryGetValue(mode, out var mia))
                    _porModalidad[mode] = mia = new List<Waiting>();

                mia.Add(new Waiting
                {
                    CharacterId = characterId, Mode = mode, Rating = cote, Party = groupe,
                    Since = Maintenant(), Order = ++_orden,
                });
                return true;
            }
        }

        /// <summary>Lo saca de donde esté. Devuelve la modalidad de la que salió, o -1.</summary>
        public static int Leave(long characterId)
        {
            lock (_candado)
            {
                foreach (var (modalidad, cola) in _porModalidad)
                {
                    int at = cola.FindIndex(uno => uno.CharacterId == characterId);
                    if (at < 0) continue;

                    cola.RemoveAt(at);
                    return modalidad;
                }
                return -1;
            }
        }

        /// <summary>Un bloc : une personne seule, ou les membres d'un même groupe dans la file.</summary>
        internal sealed record Bloc(List<Waiting> Membres)
        {
            public int Taille => Membres.Count;
            public double Cote => Membres.Average(m => (double)m.Rating);
            public DateTime Depuis => Membres.Min(m => m.Since);
            public long Ordre => Membres.Min(m => m.Order);
        }

        /// <summary>L'écart de cote permis quand le plus ancien attend depuis <paramref name="attente"/>.</summary>
        public static double EcartPermis(TimeSpan attente)
        {
            if (AttenteMax > 0 && attente.TotalSeconds >= AttenteMax) return double.PositiveInfinity;
            return EcartDepart + EcartParMinute * Math.Max(0, attente.TotalMinutes);
        }

        /// <summary>
        /// Si ya hay gente para los dos equipos, los saca de la cola y los devuelve.
        /// </summary>
        /// <remarks>
        /// Sacarlos DENTRO del candado es lo que impide que dos llamadas a la vez se lleven a la misma persona a
        /// dos combates. Voir la remarque de la classe pour la règle des cotes et des groupes.
        /// </remarks>
        public static (List<long> Blue, List<long> Red)? TryMatch(int mode, int teamSize)
        {
            if (teamSize <= 0) return null;

            lock (_candado)
            {
                if (!_porModalidad.TryGetValue(mode, out var cola)) return null;
                if (cola.Count < teamSize * 2) return null;

                var blocs = Blocs(cola, teamSize);
                var choix = Choisir(blocs, teamSize, Maintenant());
                if (choix == null) return null;

                var (azul, rojo) = choix.Value;
                var partis = new HashSet<long>(azul.Concat(rojo));
                cola.RemoveAll(w => partis.Contains(w.CharacterId));
                return (azul, rojo);
            }
        }

        /// <summary>Les blocs de la file, par ordre d'arrivée. Un groupe trop grand pour le mode part en solos.</summary>
        internal static List<Bloc> Blocs(IReadOnlyList<Waiting> cola, int teamSize)
        {
            var blocs = new List<Bloc>();
            foreach (var g in cola.GroupBy(w => w.Party == 0 ? -w.Order : w.Party))
            {
                var membres = g.OrderBy(w => w.Order).ToList();
                if (g.Key > 0 && membres.Count <= teamSize) blocs.Add(new Bloc(membres));
                else foreach (var m in membres) blocs.Add(new Bloc(new List<Waiting> { m }));
            }
            return blocs.OrderBy(b => b.Ordre).ToList();
        }

        /// <summary>
        /// Le choix de la partie : le plus ancien bloc, puis dans l'ordre d'arrivée les blocs assez proches de sa
        /// cote, jusqu'à deux camps pleins ; puis les camps les plus équilibrés. Null : pas encore de partie.
        /// </summary>
        internal static (List<long> Blue, List<long> Red)? Choisir(List<Bloc> blocs, int teamSize, DateTime maintenant)
        {
            if (blocs.Count == 0) return null;
            var ancre = blocs[0];
            double ecart = EcartPermis(maintenant - ancre.Depuis);

            var pris = new List<Bloc> { ancre };
            int total = ancre.Taille;
            foreach (var b in blocs.Skip(1))
            {
                if (total == teamSize * 2) break;
                if (total + b.Taille > teamSize * 2) continue;
                if (Math.Abs(b.Cote - ancre.Cote) > ecart) continue;
                pris.Add(b);
                total += b.Taille;
                if (total == teamSize * 2 && Partager(pris, teamSize) == null)
                {
                    // Des tailles qui ne se partagent pas en deux camps (ex. 2 + 1 + 1 + 2 en 3 contre 3 tient,
                    // mais 2 + 2 + 2 en 3 contre 3 non) : on retire le dernier et on cherche plus loin.
                    pris.RemoveAt(pris.Count - 1);
                    total -= b.Taille;
                }
            }
            if (total != teamSize * 2) return null;
            return Partager(pris, teamSize);
        }

        /// <summary>Les deux camps de taille <paramref name="teamSize"/> les plus équilibrés ; à égalité, l'arrivée.</summary>
        internal static (List<long> Blue, List<long> Red)? Partager(List<Bloc> pris, int teamSize)
        {
            int n = pris.Count;
            (double Ecart, long Arrivee, int Masque)? meilleur = null;
            for (int masque = 0; masque < (1 << n); masque++)
            {
                if ((masque & 1) == 0) continue;   // le plus ancien est toujours en bleu
                int taille = 0;
                double sBleu = 0, sRouge = 0;
                long arrivee = 0;
                for (int i = 0; i < n; i++)
                {
                    var b = pris[i];
                    double somme = b.Membres.Sum(m => (double)m.Rating);
                    if ((masque & (1 << i)) != 0) { taille += b.Taille; sBleu += somme; arrivee += b.Membres.Sum(m => m.Order); }
                    else sRouge += somme;
                }
                if (taille != teamSize) continue;
                double e = Math.Abs(sBleu / teamSize - sRouge / teamSize);
                if (meilleur == null || e < meilleur.Value.Ecart - 1e-9
                    || (Math.Abs(e - meilleur.Value.Ecart) <= 1e-9 && arrivee < meilleur.Value.Arrivee))
                    meilleur = (e, arrivee, masque);
            }
            if (meilleur == null) return null;
            var bleu = new List<long>();
            var rouge = new List<long>();
            for (int i = 0; i < n; i++)
                foreach (var m in pris[i].Membres)
                    ((meilleur.Value.Masque & (1 << i)) != 0 ? bleu : rouge).Add(m.CharacterId);
            return (bleu, rouge);
        }

        /// <summary>Sólo para los tests: deja las colas vacías.</summary>
        internal static void ForgetEverything()
        {
            lock (_candado) _porModalidad.Clear();
        }
    }
}
