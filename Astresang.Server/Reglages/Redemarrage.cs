using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Le redémarrage planifié [3.6] : « dans 1 h », avec des annonces automatiques en jeu à chaque
    /// palier (60, 30, 15, 10, 5, 3, 2, 1 minutes, puis 30 et 10 secondes), et le redémarrage à
    /// l'heure dite.
    ///
    /// Testable sans serveur : l'horloge, la façon d'annoncer et la façon de redémarrer sont
    /// données. Le serveur, lui, utilise <see cref="Serveur"/>.
    /// </summary>
    public sealed class PlanificateurRedemarrage
    {
        /// <summary>Annonce un texte à tous les joueurs ; on lui donne la clé et de quoi le remplir par langue.</summary>
        public delegate Task Annonceur(Func<string, string> texteSelonLangue);

        private readonly object _verrou = new();
        private readonly Func<DateTime> _maintenant;
        private readonly Annonceur _annoncer;
        private readonly Action<string> _redemarrer;
        private readonly Func<IReadOnlyList<TimeSpan>> _paliers;
        private readonly List<TimeSpan> _restants = new();
        private Timer? _minuterie;
        private int _enCours;

        /// <summary>L'heure du redémarrage prévu (UTC), ou null.</summary>
        public DateTime? PrevuUtc { get; private set; }
        public string Motif { get; private set; } = "";
        public string Qui { get; private set; } = "";

        /// <summary>Vrai une fois le redémarrage lancé (on ne peut plus l'annuler).</summary>
        public bool Lance { get; private set; }

        public PlanificateurRedemarrage(Func<DateTime> horlogeUtc, Annonceur annoncer, Action<string> redemarrer,
                                        Func<IReadOnlyList<TimeSpan>>? paliers = null)
        {
            _maintenant = horlogeUtc;
            _annoncer = annoncer;
            _redemarrer = redemarrer;
            _paliers = paliers ?? (() => PaliersPar(ReglagesServeur.Valeur("redemarrage.annonces_minutes")));
        }

        /// <summary>Le temps qui reste avant le redémarrage prévu, ou null.</summary>
        public TimeSpan? Reste
        {
            get
            {
                lock (_verrou)
                {
                    if (PrevuUtc is not DateTime prevu) return null;
                    TimeSpan reste = prevu - _maintenant();
                    return reste > TimeSpan.Zero ? reste : TimeSpan.Zero;
                }
            }
        }

        /// <summary>
        /// Planifie (ou replanifie) le redémarrage. Annonce tout de suite « dans X », puis à chaque
        /// palier plus court que le délai.
        /// </summary>
        public async Task<bool> PlanifierAsync(TimeSpan dans, string qui, string motif = "")
        {
            if (dans < TimeSpan.Zero) dans = TimeSpan.Zero;
            lock (_verrou)
            {
                if (Lance) return false;
                PrevuUtc = _maintenant() + dans;
                Qui = qui ?? "";
                Motif = (motif ?? "").Trim();
                _restants.Clear();
                // Un palier à moins de 5 s de l'annonce de départ ferait doublon.
                _restants.AddRange(_paliers().Where(p => p < dans - TimeSpan.FromSeconds(5)).OrderByDescending(p => p));
            }

            Console.WriteLine($"[Redémarrage] Prévu dans {TextesReglages.Duree("fr", dans)} " +
                              $"({PrevuUtc!.Value.ToLocalTime():HH:mm:ss}), demandé par {qui}" +
                              (Motif.Length > 0 ? $", motif : {Motif}" : "") + ".");
            string motifTexte = Motif;
            await _annoncer(langue => TextesReglages.Get(langue, "redemarrage.planifie",
                TextesReglages.Duree(langue, dans),
                motifTexte.Length > 0 ? TextesReglages.Get(langue, "motif", motifTexte) : ""));
            return true;
        }

        /// <summary>Annule le redémarrage prévu, et le dit aux joueurs.</summary>
        public async Task<bool> AnnulerAsync(string qui)
        {
            lock (_verrou)
            {
                if (PrevuUtc == null || Lance) return false;
                PrevuUtc = null;
                _restants.Clear();
            }
            Console.WriteLine($"[Redémarrage] Annulé par {qui}.");
            await _annoncer(langue => TextesReglages.Get(langue, "redemarrage.annule"));
            return true;
        }

        /// <summary>Un tour d'horloge : annonce le palier atteint, ou redémarre à l'heure.</summary>
        public async Task TicAsync()
        {
            // Une seconde qui déborde sur la suivante ne fait pas deux annonces.
            if (Interlocked.Exchange(ref _enCours, 1) != 0) return;
            try
            {
                TimeSpan? annonce = null;
                bool maintenant = false;
                string motif;
                lock (_verrou)
                {
                    if (PrevuUtc == null || Lance) return;
                    TimeSpan reste = PrevuUtc.Value - _maintenant();
                    motif = Motif;
                    if (reste <= TimeSpan.Zero)
                    {
                        maintenant = true;
                        Lance = true;
                        _restants.Clear();
                    }
                    else
                    {
                        // Les paliers déjà passés (serveur lent) : seulement le plus proche.
                        while (_restants.Count > 0 && reste <= _restants[0] + TimeSpan.FromMilliseconds(500))
                        {
                            annonce = _restants[0];
                            _restants.RemoveAt(0);
                        }
                    }
                }

                if (maintenant)
                {
                    Console.WriteLine("[Redémarrage] C'est l'heure : le serveur redémarre.");
                    await _annoncer(langue => TextesReglages.Get(langue, "redemarrage.maintenant"));
                    _redemarrer(motif.Length > 0 ? motif : "redémarrage planifié");
                }
                else if (annonce is TimeSpan palier)
                {
                    Console.WriteLine($"[Redémarrage] Annonce : dans {TextesReglages.Duree("fr", palier)}.");
                    await _annoncer(langue => TextesReglages.Get(langue, "redemarrage.rappel",
                                                                  TextesReglages.Duree(langue, palier)));
                }
            }
            finally
            {
                Interlocked.Exchange(ref _enCours, 0);
            }
        }

        /// <summary>Fait tourner l'horloge toutes les secondes (le serveur).</summary>
        public void Demarrer()
        {
            _minuterie ??= new Timer(_ => { try { TicAsync().GetAwaiter().GetResult(); } catch (Exception ex) { Console.WriteLine($"[Redémarrage] {ex.Message}"); } },
                                     null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        /// <summary>
        /// Les paliers d'annonce, depuis le réglage « 60,30,15,10,5,3,2,1 » (minutes), plus 30 et
        /// 10 secondes. Rend null si le texte ne va pas.
        /// </summary>
        public static IReadOnlyList<TimeSpan> PaliersPar(string minutes)
            => (LirePaliers(minutes) ?? new List<int>()).Select(m => TimeSpan.FromMinutes(m))
               .Concat(new[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10) })
               .Distinct().OrderByDescending(p => p).ToList();

        internal static List<int>? LirePaliers(string texte)
        {
            var paliers = new List<int>();
            foreach (string morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(morceau, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) || m < 1 || m > 24 * 60)
                    return null;
                if (!paliers.Contains(m)) paliers.Add(m);
            }
            paliers.Sort((a, b) => b.CompareTo(a));
            return paliers;
        }

        // ─── Le serveur ─────────────────────────────────────────────────────────────────────

        private static PlanificateurRedemarrage? _serveur;

        /// <summary>
        /// Le planificateur du serveur qui tourne : annonce à tous les personnages en jeu (une
        /// ligne d'information, dans la langue de chacun) et redémarre par
        /// <c>Program.RequestRestart</c>. Branché par <see cref="BrancherServeur"/>.
        /// </summary>
        public static PlanificateurRedemarrage? Serveur => _serveur;

        public static PlanificateurRedemarrage BrancherServeur(Annonceur annoncer, Action<string> redemarrer)
        {
            var p = new PlanificateurRedemarrage(() => DateTime.UtcNow, annoncer, redemarrer);
            p.Demarrer();
            _serveur = p;
            return p;
        }
    }

    /// <summary>Les réglages du redémarrage.</summary>
    internal sealed class ReglagesDuRedemarrage : IDeclareReglages
    {
        public const string Coupure = "redemarrage.coupure_secondes";
        private const int CoupureDeRepli = 3;

        /// <summary>Le temps laissé aux sorties pour s'écrire quand le serveur coupe les joueurs.</summary>
        public static TimeSpan AttenteDeLaCoupure()
        {
            try { return TimeSpan.FromSeconds(Math.Clamp(ReglagesServeur.Entier(Coupure), 0, 10)); }
            catch (Exception) { return TimeSpan.FromSeconds(CoupureDeRepli); }
        }

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Coupure, "Redémarrage",
                "À l'arrêt ou au redémarrage, combien de secondes au plus attendre que chaque joueur coupé soit enregistré.",
                CoupureDeRepli, 0, 10);
            yield return Reglage.Texte("redemarrage.annonces_minutes", "Redémarrage",
                "Quand annoncer un redémarrage planifié, en minutes avant (puis 30 et 10 secondes).",
                "60,30,15,10,5,3,2,1") with
            {
                Verifier = t => PlanificateurRedemarrage.LirePaliers(t) is { Count: > 0 } p ? string.Join(",", p) : null,
                Attendu = "des minutes séparées par des virgules, par exemple 60,30,15,10,5,3,2,1",
            };
        }
    }
}
