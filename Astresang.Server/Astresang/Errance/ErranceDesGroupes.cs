using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Maps;

namespace Astresang.Server.Ajouts.Errance
{
    /// <summary>
    /// Les groupes de monstres qui errent (étape D1b-132, lot J08, INV-024 et INV-032 ; allumée par D1b-243) : sur
    /// chaque carte où quelqu'un se tient hors combat, chaque groupe fait de temps en temps quelques pas, vus de tous
    /// (le <c>jsj</c> d'une marche, au numéro du groupe), comme à l'officiel.
    /// </summary>
    /// <remarks>
    /// <para>D1b-132 l'avait livrée éteinte : rythme et portée officiels non mesurés, et un groupe agressif qui bouge
    /// peut attaquer un joueur immobile (même règle que DV.137 pour un groupe qui apparaît, gardée par le responsable).
    /// D1b-243 la rallume avec des valeurs <b>supposées</b> (l'officiel ne les publie pas) : chaque groupe a son propre
    /// délai, tiré entre la moitié et une fois et demie de <see cref="ClePause"/> (30 s), marche <see cref="ClePas"/>
    /// cases au plus (3), et reste à <see cref="CleRayon"/> cases au plus (5) de la case où il a été vu la première fois
    /// (sans cette laisse, un groupe finissait par traverser toute la carte).</para>
    /// <para>Ne bougent jamais : une salle de donjon, un dojo, un groupe à composition fixe, un groupe en combat. Un
    /// groupe ne va que sur une case où il aurait pu apparaître (ni bord, ni PNJ, ni interactif, ni départ d'un
    /// passage), jamais sur un personnage ni sur un autre groupe ; le combat et la case d'arrivée sont revérifiés sous
    /// le verrou des groupes, juste avant de poser. La marche n'est envoyée qu'aux joueurs hors combat.</para>
    /// <para>Charge : une minuterie d'une seconde, seulement les cartes où un joueur se tient, au plus
    /// <see cref="MaxParCarte"/> groupes par carte et par seconde.</para>
    /// </remarks>
    public static class ErranceDesGroupes
    {
        public const string CleActif = "monstres.errance";
        public const string ClePause = "monstres.errance_pause_s";
        public const string ClePas = "monstres.errance_pas";
        public const string CleRayon = "monstres.errance_rayon";

        /// <summary>Valeurs de départ, supposées (l'officiel ne publie ni le rythme ni la portée).</summary>
        public const int PauseDefaut = 30, PasDefaut = 3, RayonDefaut = 5;

        /// <summary>Au plus autant de groupes bougent sur une même carte dans la même seconde.</summary>
        internal const int MaxParCarte = 2;

        /// <summary>Ce que l'errance retient d'un groupe : sa case de départ (la laisse) et l'heure de son prochain pas.</summary>
        internal sealed class Suivi
        {
            public int Origine;
            public long Prochain;
            public long VuLe;
        }

        private static readonly ConcurrentDictionary<long, Suivi> Suivis = new();
        private static Timer? _minuterie;
        private static long _dernierMenage;
        private static int _enCours;

        internal static void Abonner()
        {
            _minuterie ??= new Timer(_ => _ = TourAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        /// <summary>Pour les tests : oublier les groupes suivis.</summary>
        internal static void Oublier() => Suivis.Clear();

        private static async Task TourAsync()
        {
            try
            {
                if (!ReglagesServeur.Booleen(CleActif)) return;
                if (Interlocked.Exchange(ref _enCours, 1) != 0) return;
                try
                {
                    long maintenant = Environment.TickCount64;
                    var joueurs = SessionRegistry.InWorld();
                    var enCombat = joueurs.Where(s => s.State.IsInFight).Select(s => s.State.CurrentFightMobId).ToHashSet();
                    var reglage = new Reglage((int)ReglagesServeur.Entier(ClePause), (int)ReglagesServeur.Entier(ClePas),
                                              (int)ReglagesServeur.Entier(CleRayon));
                    foreach (var surLaCarte in joueurs.Where(s => !s.State.IsInFight).GroupBy(s => s.State.MapId))
                    {
                        await FaireErrerAsync(surLaCarte.Key, surLaCarte.Select(s => s.State.CellId).ToHashSet(), enCombat,
                                              reglage, maintenant, Random.Shared);
                    }
                    Menage(maintenant);
                }
                finally
                {
                    Interlocked.Exchange(ref _enCours, 0);
                }
            }
            catch (Exception ex)
            {
                // Une minuterie : une exception qui en sort arrêterait le serveur.
                Console.WriteLine($"[Errance] Tour manqué : {ex.Message}");
            }
        }

        internal readonly record struct Reglage(int PauseS, int Pas, int Rayon);

        private static async Task FaireErrerAsync(long carte, HashSet<int> personnages, HashSet<long> enCombat, Reglage r,
                                                  long maintenant, Random hasard)
        {
            if (carte <= 0 || DungeonManager.IsRoom(carte) || Kanojedo.IsDojo(carte)) return;

            var groupes = MobSpawnManager.GetMobsForMap(carte);
            var prets = Prets(groupes.Where(g => g.Members.Count > 0 && !g.Modular && !enCombat.Contains(g.MobId)),
                              r.PauseS, maintenant, hasard);
            if (prets.Count == 0) return;

            HashSet<int>? permises = null, interdites = null;
            foreach (var (groupe, suivi) in prets)
            {
                permises ??= MobSpawnManager.GetInnerWalkableCells(carte).ToHashSet();
                interdites ??= MobSpawnManager.CasesInterditesAuxGroupes(carte);

                var occupees = new HashSet<int>(personnages);
                occupees.UnionWith(MobSpawnManager.GetMobsForMap(carte).Select(g => g.CellId));
                // D1b-214 : un groupe ne passe ni ne s'arrête sur un PNJ, un interactif ou le départ d'un passage.
                occupees.UnionWith(interdites);

                var chemin = Choisir(groupe.CellId, r.Pas, DansLaLaisse(permises, suivi.Origine, r.Rayon),
                                     c => Securite.Controles.ControleMarche.Marchable(carte, c), occupees, hasard);
                if (chemin.Count < 2) continue;

                int vers = Sens(chemin[^2], chemin[^1]);
                int arrivee = chemin[^1];
                long mobId = groupe.MobId;
                if (!MobSpawnManager.DeplacerGroupe(carte, mobId, chemin[0], arrivee, vers,
                        () => EncoreLibre(carte, mobId, arrivee))) continue;

                // fightId 0 : seuls les joueurs hors combat l'entendent (un monstre en combat porte aussi un numéro négatif).
                await SessionRegistry.BroadcastToMapAsync(carte,
                    ConnectionProtocol.BuildActorMoved(mobId, chemin.Select(c => (long)c).ToList(), vers), fightId: 0);
                Console.WriteLine($"[Errance] Le groupe {mobId} va de {chemin[0]} à {arrivee} sur la carte {carte}.");

                // Il a pu entrer dans le champ de vision de quelqu'un qui ne bouge pas (DV.137).
                Agression.Guetteur.SurGroupePose(carte);
            }
        }

        /// <summary>
        /// Les groupes dont le prochain pas est venu (au plus <see cref="MaxParCarte"/>). Un groupe vu pour la première fois
        /// retient sa case (la laisse) et tire son premier délai : rien ne bouge à l'instant où l'on arrive sur une carte.
        /// </summary>
        internal static List<(MobSpawnManager.MobGroup Groupe, Suivi Suivi)> Prets(IEnumerable<MobSpawnManager.MobGroup> groupes,
                                                                                int pauseS, long maintenant, Random hasard)
        {
            var prets = new List<(MobSpawnManager.MobGroup, Suivi)>();
            foreach (var g in groupes)
            {
                var suivi = Suivis.GetOrAdd(g.MobId, _ => new Suivi { Origine = g.CellId, Prochain = maintenant + Delai(pauseS, hasard) });
                suivi.VuLe = maintenant;
                if (maintenant < suivi.Prochain || prets.Count >= MaxParCarte) continue;
                suivi.Prochain = maintenant + Delai(pauseS, hasard);
                prets.Add((g, suivi));
            }
            return prets;
        }

        /// <summary>Le délai avant le prochain pas d'un groupe, en millisecondes : entre la moitié et 1,5 fois la pause.</summary>
        internal static long Delai(int pauseS, Random hasard)
        {
            long ms = Math.Max(1, pauseS) * 1000L;
            return ms / 2 + (long)(hasard.NextDouble() * ms);
        }

        /// <summary>Les cases permises à <paramref name="rayon"/> cases au plus de la case d'origine du groupe.</summary>
        internal static HashSet<int> DansLaLaisse(IEnumerable<int> permises, int origine, int rayon)
            => permises.Where(c => MapGeometry.Distance(origine, c) <= Math.Max(1, rayon)).ToHashSet();

        /// <summary>Sous le verrou des groupes : personne n'a pris ce groupe en combat ni ne se tient sur l'arrivée.</summary>
        private static bool EncoreLibre(long carte, long mobId, int arrivee)
        {
            foreach (var s in SessionRegistry.InWorld())
            {
                if (s.State.IsInFight && s.State.CurrentFightMobId == mobId) return false;
                if (!s.State.IsInFight && s.State.MapId == carte && s.State.CellId == arrivee) return false;
            }
            return true;
        }

        /// <summary>Une fois par minute : oublier les groupes pas revus depuis dix minutes (vaincus, cartes vides).</summary>
        private static void Menage(long maintenant)
        {
            if (maintenant - Interlocked.Read(ref _dernierMenage) < 60_000) return;
            Interlocked.Exchange(ref _dernierMenage, maintenant);
            foreach (var (id, suivi) in Suivis)
                if (maintenant - suivi.VuLe > 600_000) Suivis.TryRemove(id, out _);
        }

        /// <summary>
        /// Un chemin de <paramref name="pas"/> cases au plus, dans les quatre sens d'un monstre, vers une case permise
        /// et libre. Le départ en tête ; vide quand rien n'est permis.
        /// </summary>
        internal static List<int> Choisir(int depart, int pas, IReadOnlySet<int> permises, Func<int, bool> marchable,
                                          IReadOnlySet<int> occupees, Random hasard)
        {
            var venu = new Dictionary<int, int> { [depart] = -1 };
            var arrivees = new List<int>();
            var bord = new List<int> { depart };

            for (int i = 0; i < pas; i++)
            {
                var suivant = new List<int>();
                foreach (int ici in bord)
                {
                    foreach (int la in MapGeometry.GetNeighbors(ici))
                    {
                        if (venu.ContainsKey(la) || occupees.Contains(la) || !marchable(la)) continue;
                        venu[la] = ici;
                        suivant.Add(la);
                        if (permises.Contains(la)) arrivees.Add(la);
                    }
                }
                bord = suivant;
            }

            var chemin = new List<int>();
            if (arrivees.Count == 0) return chemin;
            for (int c = arrivees[hasard.Next(arrivees.Count)]; c >= 0; c = venu[c]) chemin.Add(c);
            chemin.Reverse();
            return chemin;
        }

        /// <summary>L'orientation d'un pas : 1 sud-est, 3 sud-ouest, 5 nord-ouest, 7 nord-est.</summary>
        internal static int Sens(int de, int vers)
        {
            var (x, y) = MapGeometry.CellToPoint(de);
            var (u, v) = MapGeometry.CellToPoint(vers);
            return u > x ? 1 : v < y ? 3 : u < x ? 5 : 7;
        }
    }

    /// <summary>Les réglages de l'errance, dans le panel (module « Monstres »).</summary>
    internal sealed class ReglagesErrance : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ErranceDesGroupes.CleActif, "Monstres",
                "Les groupes de monstres errent, comme à l'officiel : sur une carte où quelqu'un se tient, chaque groupe fait " +
                "quelques pas de temps en temps (jamais en donjon). Un groupe agressif qui bouge peut alors attaquer un joueur immobile.", true);
            yield return Reglage.Nombre(ErranceDesGroupes.ClePause, "Monstres",
                "Errance : secondes en moyenne entre deux déplacements d'un même groupe (tirées entre la moitié et 1,5 fois ; " +
                "valeur supposée, l'officiel ne la publie pas).", ErranceDesGroupes.PauseDefaut, 3, 3600);
            yield return Reglage.Nombre(ErranceDesGroupes.ClePas, "Monstres",
                "Errance : cases au plus par déplacement (valeur supposée).", ErranceDesGroupes.PasDefaut, 1, 10);
            yield return Reglage.Nombre(ErranceDesGroupes.CleRayon, "Monstres",
                "Errance : un groupe reste à ce nombre de cases au plus de l'endroit où il est apparu (valeur supposée).",
                ErranceDesGroupes.RayonDefaut, 1, 20);
        }
    }

    /// <summary>Le module, au démarrage.</summary>
    internal sealed class ModuleErrance : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Errance",
                "les groupes de monstres qui errent quand le réglage monstres.errance est allumé",
                ErranceDesGroupes.Abonner) { Apres = new[] { "Database" } };
        }
    }
}
