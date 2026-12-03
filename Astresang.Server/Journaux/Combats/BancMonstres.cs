using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Journaux.Combats
{
    public static partial class BancRejeu
    {
        internal sealed record ManoeuvreMonstre(string Geste, int Sort = 0, int Grade = 1,
            int PorteeMin = 0, int PorteeMax = 0, int EtatDePhase = 0, int Glyphe = 0,
            int Invocation = 0, int[]? Renforts = null, int[]? Epargner = null, bool FrapperAvant = false,
            int[]? GlyphesEtat = null, int[]? GlyphesCible = null, int EtatJoueur = 0,
            int[]? Eloigner = null, int Distance = 0, int[]? GlyphesInterdits = null,
            int[]? TuerPres = null, int[]? SortsAvant = null, int EtatBoss = 0, int Joueurs = 0,
            int[]? Pousser = null, int[]? Contre = null, int RetraitPA = 0, int EtatFinirColle = 0,
            int Invoquer = 0, int[]? FrapperPres = null, int PresDuBoss = 0, bool HorsLigne = false);

        /// <summary>
        /// D1b-309 : les règles de boss que le tour ordinaire du joueur respecte (pas un geste à part).
        /// <c>Eloigner</c> : ces monstres (l'id du boss compris) explosent ou tuent d'un coup autour d'eux ; le joueur
        /// finit sa marche à <c>Distance</c> cases d'eux au moins et ne les frappe que de là.
        /// <c>GlyphesInterdits</c> : ces glyphes et pièges tuent qui y entre ; il n'y marche jamais.
        /// <c>TuerPres</c> : ces monstres ne se tuent que collés au boss (leur mort lui retire l'Invulnérable).
        /// <c>SortsAvant</c> : sorts lancés sur le boss au début du tour (retrait de PM, état demandé…).
        /// <c>EtatBoss</c> : le boss ne se frappe que s'il porte cet état (sa mort sans lui tue les joueurs) ; les
        /// <c>SortsAvant</c> ne partent que s'il ne l'a pas. <c>Joueurs</c> : combien de joueurs (un pose, l'autre frappe).
        /// D1b-309d : <c>Pousser</c> contre <c>Contre</c> : ces monstres se poussent contre ceux-là (dégâts de poussée,
        /// déclencheur PMD) ; <c>RetraitPA</c> : le sort qui retire ses PA à un monstre à pousser qui est Indéplaçable
        /// (97) parce qu'il a eu les PA de lancer le sort qui le lui donne. <c>EtatFinirColle</c> : sous cet état, le
        /// joueur finit son tour collé au boss (son déclencheur de fin de tour lève l'Invulnérable autour de lui).
        /// <c>Invoquer</c> : le sort d'invocation que le joueur lance à la fin de son tour s'il n'a plus de créature ;
        /// <c>FrapperPres</c> : ces combattants (de n'importe quel camp) se frappent une fois, au début du tour, quand
        /// le boss (ou un autre de son espèce) est à <c>PresDuBoss</c> cases d'eux au plus (Lonyon : la créature du
        /// joueur devient un Feu des âmes perdues à sa fin de tour ; frappé, le Feu lève l'Invulnérable à 2 cases).
        /// <c>HorsLigne</c> : un monstre frappé tue tout ennemi en ligne ou en diagonale avec lui (Guerrier de Kaos
        /// 4016 : 5584, 5647) ; le joueur se tient hors des lignes des monstres et ne frappe que ceux qui n'ont aucun
        /// joueur dans leurs lignes.
        /// </summary>
        internal static bool AdesRegles(ManoeuvreMonstre? plan)
            => plan != null && (plan.Eloigner != null || plan.GlyphesInterdits != null || plan.TuerPres != null
                                || plan.SortsAvant != null || plan.Pousser != null || plan.EtatFinirColle > 0
                                || plan.FrapperPres != null || plan.HorsLigne);

        private static readonly Lazy<Dictionary<int, ManoeuvreMonstre>> ManoeuvresMonstres = new(() =>
        {
            string fichier = Paths.Resolve("banc-monstres.json");
            return File.Exists(fichier) ? LireManoeuvres(File.ReadAllText(fichier)) : new();
        });

        /// <summary>Les gestes de <c>datos/banc-monstres.json</c>, par monstre.</summary>
        internal static Dictionary<int, ManoeuvreMonstre> LireManoeuvres(string json)
            => JsonSerializer.Deserialize<Dictionary<int, ManoeuvreMonstre>>(json,
                   new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

        /// <summary>D1b-309 : une case où finir sa marche, à <c>Distance</c> cases au moins de ce qu'il faut éloigner.</summary>
        internal static bool CaseSure(ManoeuvreMonstre plan, int cellule, IEnumerable<Fighter> ennemis)
            => ennemis.Where(f => f.IsAlive && plan.Eloigner != null && plan.Eloigner.Contains(f.MonsterId))
                .All(f => MapGeometry.Distance(cellule, f.CellId) >= plan.Distance);

        /// <summary>D1b-309 : si le joueur, d'où il est, peut frapper ce monstre selon les règles du boss.
        /// D1b-309d : <paramref name="jumeaux"/>, les autres monstres du groupe de la même espèce que le boss (deux
        /// Qu'Tan) : tuer collé à l'un d'eux compte aussi.</summary>
        internal static bool PeutFrapper(ManoeuvreMonstre plan, Fighter monstre, Fighter joue, Fighter? boss,
            IEnumerable<Fighter>? jumeaux = null)
            => monstre.IsAlive
               && (plan.Epargner == null || !plan.Epargner.Contains(monstre.MonsterId))
               && (plan.TuerPres == null || !plan.TuerPres.Contains(monstre.MonsterId)
                   || (boss is { IsAlive: true } && MapGeometry.Distance(monstre.CellId, boss.CellId) <= 1)
                   || (jumeaux ?? Enumerable.Empty<Fighter>()).Any(j => j.IsAlive && MapGeometry.Distance(monstre.CellId, j.CellId) <= 1))
               && (plan.Eloigner == null || !plan.Eloigner.Contains(monstre.MonsterId)
                   || MapGeometry.Distance(joue.CellId, monstre.CellId) >= plan.Distance)
               && (monstre != boss || plan.EtatBoss == 0 || monstre.Buffs.TieneEstado(plan.EtatBoss));

        private static int JoueursPour(ManoeuvreMonstre? plan) => plan is { Joueurs: > 0 } ? plan.Joueurs : plan?.Geste switch
        {
            "collision" or "telefrag" or "soin" => 2,
            _ => 1,
        };

        private static async Task<bool> JouerLaManoeuvreAsync(FightInstance combat, Fighter joue, Fighter boss,
            ManoeuvreMonstre plan, List<Place> places)
        {
            var allie = combat.Azul.FirstOrDefault(f => f.IsAlive && !f.EsInvocado && f != joue);
            var sol = MapManager.GetFightWalkable(combat.ArenaMapId);
            int visee = -1;

            Task MarcherVersAsync(IEnumerable<int> destinations, Func<int, bool>? sure = null)
                => MarcherPourLaManoeuvreAsync(combat, joue, places, destinations, sure);

            bool protege = boss.Buffs.TieneEstado(Vagues.EtatInvulnerable);
            if (!protege && plan.Glyphe > 0 && plan.Geste == "collision" && SpellStates.KeepsFromDealingDamage(joue))
            {
                var glyphes = combat.Glifos.Where(g => g.Hechizo == plan.Glyphe && g.SeDisparaAlAcabarElTurno);
                var libres = glyphes.SelectMany(g => g.Casillas).Where(c => combat.Todos.All(f =>
                    f == joue || !f.IsAlive || f.CellId != c)).ToArray();
                if (libres.Length > 0) await MarcherVersAsync(libres);
                else if (sol != null)
                    await MarcherVersAsync(sol.Where(c => MapGeometry.Distance(c, boss.CellId) == 5));
                return true;
            }
            if (!protege) return false;

            switch (plan.Geste)
            {
                case "poussee":
                case "collision":
                {
                    if (sol == null) return true;
                    bool collision = plan.Geste == "collision";
                    if (collision && allie == null) return true;

                    // D1b-186 : le Crunchidor ne réagit au déplacement (M) qu'après un coup dans l'élément de sa
                    // phase (12291 -> 12292) : un coup de chaque élément, puis la poussée.
                    if (plan.FrapperAvant && !collision)
                        foreach (int sort in SortsDesQuatreElements)
                        {
                            if (!joue.IsAlive || combat.CurrentFighter != joue || combat.FinPendiente != 0) break;
                            await DansLaPlaceDe(places, joue.Id, () =>
                                FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(boss.CellId, sort)));
                        }

                    var pousse = collision ? allie! : boss;
                    var occupees = combat.Todos.Where(f => f.IsAlive && f != pousse && !f.EstaCargado)
                        .Select(f => f.CellId).ToHashSet();
                    var centres = CentresDePoussee(pousse.CellId, collision ? boss.CellId : null, sol, occupees);
                    var enPortee = sol.Where(c => centres.Any(v => EnPortee(c, v, plan)));
                    if (centres.Count == 0 && collision)
                    {
                        // Le joueur le plus lent se met entre le lanceur et le boss pour servir de projectile.
                        if (joue.Initiative < allie!.Initiative)
                            await MarcherVersAsync(MapGeometry.GetNeighbors(boss.CellId).Where(c =>
                                sol.Contains(c) && sol.Contains(MapGeometry.Reflejar(boss.CellId, c))));
                        else
                            await MarcherVersAsync(sol.Where(c => MapGeometry.Distance(c, boss.CellId) == 4));
                        break;
                    }
                    await MarcherVersAsync(enPortee);
                    visee = centres.FirstOrDefault(v => EnPortee(joue.CellId, v, plan), -1);
                    break;
                }

                case "telefrag":
                {
                    if (allie == null || sol == null) return true;
                    // Reloj de Bolsillo n'est armé qu'avec l'état de la demi-heure (3648).
                    bool demiHeure = boss.Buffs.TieneEstado(plan.EtatDePhase);
                    if (demiHeure && MapGeometry.Reflejar(boss.CellId, joue.CellId) == allie.CellId)
                    {
                        visee = boss.CellId;
                        break;
                    }
                    var danger = combat.Glifos.Where(g => g.Hechizo == plan.Glyphe).SelectMany(g => g.Casillas).ToHashSet();
                    var couples = sol.Where(c => MapGeometry.Distance(c, boss.CellId) is >= 1 and <= 5)
                        .Select(c => (Lanceur: c, Miroir: MapGeometry.Reflejar(boss.CellId, c)))
                        .Where(p => sol.Contains(p.Miroir) && !danger.Contains(p.Lanceur) && !danger.Contains(p.Miroir));
                    // Le même couple est choisi par les deux joueurs au début de leurs tours.
                    var (lanceur, miroir) = couples.OrderBy(p =>
                            demiHeure && allie.CellId == (joue.Initiative > allie.Initiative ? p.Miroir : p.Lanceur) ? 0 : 1)
                        .ThenBy(p =>
                            MapGeometry.Distance(joue.CellId, joue.Initiative > allie.Initiative ? p.Lanceur : p.Miroir)
                            + MapGeometry.Distance(allie.CellId, joue.Initiative > allie.Initiative ? p.Miroir : p.Lanceur))
                        .ThenBy(p => p.Lanceur).FirstOrDefault((-1, -1));
                    if (lanceur < 0) break;
                    await MarcherVersAsync(new[] { joue.Initiative > allie.Initiative ? lanceur : miroir },
                        c => !danger.Contains(c));
                    if (demiHeure && MapGeometry.Reflejar(boss.CellId, joue.CellId) == allie.CellId)
                        visee = boss.CellId;
                    break;
                }

                case "soin":
                    if (allie == null) return true;
                    if (joue.CurrentHP < joue.MaxHP && MapGeometry.Distance(joue.CellId, boss.CellId) > 1)
                        await MarcherVersAsync(MapGeometry.GetNeighbors(boss.CellId));
                    if (allie.CurrentHP < allie.MaxHP && MapGeometry.Distance(allie.CellId, boss.CellId) == 1)
                        visee = allie.CellId;
                    break;

                case "glyphes":
                {
                    // D1b-236 : une mécanique en deux temps, lue dans le client. Sans l'état de phase, le joueur
                    // marche dans un glyphe qui le donne (GlyphesEtat) ; avec lui, dans un glyphe qui le consomme
                    // (GlyphesCible). Le Founoroshi : les glyphes Extincteur (16805-16808) donnent « Extinction des
                    // feux » (1881), l'Étincelle d'un Feu de Bengale (16863) l'éteint ; tous éteints, 16859 retire
                    // l'Invulnérable.
                    for (int etape = 0; etape < 4 && joue.IsAlive && joue.CurrentMP > 0
                                        && combat.CurrentFighter == joue && combat.FinPendiente == 0; etape++)
                    {
                        var voulus = joue.Buffs.TieneEstado(plan.EtatDePhase) ? plan.GlyphesCible : plan.GlyphesEtat;
                        if (voulus == null) break;
                        var occupees = combat.Todos.Where(f => f.IsAlive && f != joue).Select(f => f.CellId).ToHashSet();
                        var cases = combat.Glifos.Where(g => voulus.Contains(g.Hechizo) && !g.Gastado)
                            .SelectMany(g => g.Casillas).Where(c => !occupees.Contains(c)).ToArray();
                        if (cases.Length == 0 || cases.Contains(joue.CellId)) break;
                        int avant = joue.CellId;
                        await MarcherVersAsync(cases);
                        if (joue.CellId == avant) break;
                    }
                    break;
                }

                case "invoquer-pres":
                {
                    // D1b-236 : un sort que le joueur pose sur une case libre à côté de lui, assez près du boss pour
                    // que son effet de zone le touche. Le Shogun Tofugawa : la Lanterne des Spiritueurs (17295, sort
                    // commun, « HS=2083 » : EtatJoueur) pose une lanterne qui donne « Lueur d'Externam » (2020) à
                    // 3 cases ; sous 2020, son Chevaucheur de Brume (17479 -> 17483) lui retire l'Invulnérable.
                    if (sol == null) return true;
                    int pres = Math.Max(1, plan.PorteeMax);
                    if (MapGeometry.Distance(joue.CellId, boss.CellId) > pres)
                        await MarcherVersAsync(sol.Where(c => MapGeometry.Distance(c, boss.CellId) >= 1
                                                              && MapGeometry.Distance(c, boss.CellId) <= pres));
                    var prises = combat.Todos.Where(f => f.IsAlive).Select(f => f.CellId).ToHashSet();
                    visee = MapGeometry.GetNeighbors(joue.CellId)
                        .Where(c => sol.Contains(c) && !prises.Contains(c))
                        .OrderBy(c => MapGeometry.Distance(c, boss.CellId)).FirstOrDefault(-1);
                    break;
                }

                case "attendre-invocation":
                    // L'invocation doit faire son tour. Le joueur se rapproche sans la tuer.
                    var invocations = combat.Rojo.Where(f => f.IsAlive && f.MonsterId == plan.Invocation).ToArray();
                    var autour = MapGeometry.GetNeighbors(boss.CellId).Where(c => sol == null || sol.Contains(c));
                    await MarcherVersAsync(autour, c => invocations.All(f => MapGeometry.Distance(c, f.CellId) > 1));
                    break;

                default:
                    return false;
            }

            if (visee >= 0 && joue.IsAlive && combat.CurrentFighter == joue && combat.FinPendiente == 0)
            {
                // Le client envoie la case visée. On cherche celle qui aboutit sur la bonne case
                // après la confusion, en utilisant la même rotation que le moteur.
                int caseVisee = plan.Geste == "telefrag" ? CorrigerLaVisee(combat, joue, visee) : visee;
                if (caseVisee >= 0)
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(caseVisee, plan.Sort)));
            }
            return true;
        }

        /// <summary>
        /// D1b-309 : le tour du joueur des donjons quand le boss a des règles (<see cref="AdesRegles"/>). Comme le tour
        /// d'essai (les quatre éléments et le neutre, à toute portée), mais il marche seulement par des cases sûres et
        /// choisit ses cibles selon les règles.
        /// </summary>
        private static async Task JouerUnTourAvecReglesAsync(FightInstance combat, Fighter joue, Fighter? boss,
            List<Place> places, ManoeuvreMonstre plan)
        {
            bool Vif() => joue.IsAlive && combat.CurrentFighter == joue && combat.FinPendiente == 0
                          && !combat.TurnAwaitingConfirmation;
            bool BossDebout() => boss is { IsAlive: true };
            HashSet<int> Danger() => plan.GlyphesInterdits == null
                ? new HashSet<int>()
                : combat.Glifos.Where(g => plan.GlyphesInterdits.Contains(g.Hechizo)).SelectMany(g => g.Casillas).ToHashSet();
            bool AEloigner(Fighter f) => f.IsAlive && plan.Eloigner != null && plan.Eloigner.Contains(f.MonsterId);
            bool Sure(int c) => CaseSure(plan, c, combat.Enemigos(joue.Id));
            var jumeaux = boss == null ? new List<Fighter>()
                : combat.Enemigos(joue.Id).Where(f => f != boss && f.MonsterId == boss.MonsterId).ToList();
            bool LigneLibre(Fighter f) => !plan.HorsLigne
                || !combat.Azul.Concat(combat.Rojo).Where(p => p.IsAlive && !p.IsMonster && p.TeamId == joue.TeamId)
                    .Any(p => EnLigneOuDiagonale(p.CellId, f.CellId));
            Fighter? Cible() => combat.Enemigos(joue.Id).Where(f => PeutFrapper(plan, f, joue, boss, jumeaux) && LigneLibre(f))
                .OrderBy(f => f.Buffs.TieneEstado(Vagues.EtatInvulnerable) ? 1 : 0)
                .ThenBy(f => MapGeometry.Distance(joue.CellId, f.CellId)).FirstOrDefault();

            async Task MarcherVersAsync(int vers, bool colle)
            {
                if (joue.CurrentMP <= 0) return;
                var danger = Danger();
                int Ecart(int c) => colle ? Math.Abs(MapGeometry.Distance(c, vers) - 1) : MapGeometry.Distance(c, vers);
                var chemin = FightHandler.RejeuChemins(combat, joue)
                    .Where(p => !p.Value.Skip(1).Any(danger.Contains) && Sure(p.Key))
                    .OrderBy(p => Ecart(p.Key)).ThenBy(p => p.Value.Count).ThenBy(p => p.Key)
                    .Select(p => p.Value).FirstOrDefault();
                bool iciVaut = Sure(joue.CellId) && !danger.Contains(joue.CellId)
                               && (chemin == null || Ecart(joue.CellId) <= Ecart(chemin[^1]));
                if (iciVaut) return;
                // Sans case sûre à portée, le plus loin possible de ce qui explose.
                chemin ??= combat.Enemigos(joue.Id).Where(AEloigner).Select(f => f.CellId).FirstOrDefault(-1) is int loin and >= 0
                    ? FightHandler.RejeuCaseLoinDe(combat, joue, loin) : null;
                if (chemin is { Count: > 1 })
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
            }

            // Les sorts du début de tour, sur le boss (au contact si le boss le permet).
            if (plan.SortsAvant != null && BossDebout() && (plan.EtatBoss == 0 || !boss!.Buffs.TieneEstado(plan.EtatBoss)))
            {
                if (plan.Distance <= 1) await MarcherVersAsync(boss!.CellId, colle: true);
                foreach (int sort in plan.SortsAvant)
                {
                    if (!Vif() || !BossDebout()) break;
                    if (!joue.SpellIds.Contains(sort)) joue.SpellIds.Add(sort);
                    joue.SpellGrades.TryAdd(sort, 1);
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(boss!.CellId, sort)));
                }
            }

            // D1b-309d : frapper ce qui lève l'Invulnérable du boss quand il est assez près.
            if (plan.FrapperPres != null && Vif())
            {
                var bosses = jumeaux.Append(boss).Where(f => f is { IsAlive: true }).ToList();
                int pres = plan.PresDuBoss > 0 ? plan.PresDuBoss : 1;
                var aFrapper = combat.Todos.FirstOrDefault(f => f.IsAlive && f.IsMonster && plan.FrapperPres.Contains(f.MonsterId)
                    && bosses.Any(b => MapGeometry.Distance(b!.CellId, f.CellId) <= pres));
                if (aFrapper != null)
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(aFrapper.CellId, SortsDesQuatreElements[0])));
            }

            // D1b-309d : pousser un monstre contre un autre (ou lui retirer les PA qui le rendent Indéplaçable).
            if (plan.Pousser != null && Vif()) await PousserContreAsync(combat, joue, places, plan, Vif);

            // D1b-309d : hors des lignes et des diagonales de tous les monstres, au plus court.
            if (plan.HorsLigne && Vif() && joue.CurrentMP > 0)
            {
                var monstres = combat.Enemigos(joue.Id).Where(f => f.IsAlive).Select(f => f.CellId).ToList();
                bool Abri(int c) => monstres.All(m => !EnLigneOuDiagonale(c, m));
                if (!Abri(joue.CellId))
                {
                    var chemin = FightHandler.RejeuChemins(combat, joue).Where(p => Abri(p.Key))
                        .OrderBy(p => p.Value.Count).ThenBy(p => p.Key).Select(p => p.Value).FirstOrDefault();
                    if (chemin is { Count: > 1 })
                        await DansLaPlaceDe(places, joue.Id, () =>
                            FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
                }
            }

            if (Vif() && !plan.HorsLigne)
            {
                var cible = Cible();
                // D1b-309d : marqué, finir le tour collé au boss ; on frappe ensuite de là.
                if (plan.EtatFinirColle > 0 && BossDebout() && joue.Buffs.TieneEstado(plan.EtatFinirColle))
                    await MarcherVersAsync(boss!.CellId, colle: true);
                // Pour tuer près du boss, se coller au boss : l'invocation qui chasse le joueur vient s'y mettre.
                else if (plan.TuerPres != null && BossDebout() && (cible == null || plan.TuerPres.Contains(cible.MonsterId)
                                                              || cible == boss))
                    await MarcherVersAsync(boss!.CellId, colle: true);
                else if (cible != null)
                    await MarcherVersAsync(cible.CellId, colle: false);
                // Personne à frapper d'ici : se mettre à bonne distance du boss, puis frapper de là.
                else if (BossDebout())
                    await MarcherVersAsync(boss!.CellId, colle: false);
            }

            int lancers = SortsDesQuatreElements.Length * 2;
            for (int i = 0; i < lancers && Vif(); i++)
            {
                var cible = Cible();
                if (cible == null) break;
                int sort = SortsDesQuatreElements[i % SortsDesQuatreElements.Length];
                if (!joue.SpellIds.Contains(sort)) break;
                await DansLaPlaceDe(places, joue.Id, () =>
                    FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(cible.CellId, sort)));
            }

            // D1b-309d : une créature pour la fin du tour, au plus près du boss.
            if (plan.Invoquer > 0 && Vif() && BossDebout()
                && !combat.Todos.Any(f => f.IsAlive && f.EsInvocado && f.Invocador == joue.Id
                                          && (plan.FrapperPres == null || !plan.FrapperPres.Contains(f.MonsterId))))
            {
                DonnerLeSort(joue, plan.Invoquer, GradeDInvocation);
                var sol = MapManager.GetFightWalkable(combat.ArenaMapId);
                var prises = combat.Todos.Where(f => f.IsAlive).Select(f => f.CellId).ToHashSet();
                int ou = MapGeometry.GetNeighbors(joue.CellId).Where(c => (sol == null || sol.Contains(c)) && !prises.Contains(c))
                    .OrderBy(c => MapGeometry.Distance(c, boss!.CellId)).FirstOrDefault(-1);
                if (ou >= 0)
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(ou, plan.Invoquer)));
            }

            if (Vif())
                await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
        }

        /// <summary>D1b-309d : deux cases sur une même ligne ou une même diagonale du plateau.</summary>
        internal static bool EnLigneOuDiagonale(int a, int b)
        {
            var (ax, ay) = MapGeometry.CellToPoint(a);
            var (bx, by) = MapGeometry.CellToPoint(b);
            return ax == bx || ay == by || Math.Abs(ax - bx) == Math.Abs(ay - by);
        }

        /// <summary>Le grade des invocations des règles : 629 grade 5 du client (au contact, une par tour).</summary>
        internal const int GradeDInvocation = 5;

        /// <summary>
        /// D1b-309d : le sort de poussée donné au joueur, 3062 grade 4 du client : 3 cases, en ligne, de 1 à 7 cases,
        /// sans ligne de vue, sans limite de lancers.
        /// </summary>
        internal const int SortDePoussee = 3062, GradeDePoussee = 4, PousseeCases = 3, PousseePorteeMax = 7;

        /// <summary>Le grade du retrait de PA des règles : 24983 grade 3 du client, -3 PA pour un tour, 1 à 10 cases.</summary>
        internal const int GradeDuRetraitPA = 3, PorteeDuRetraitPA = 10;

        private static readonly (int X, int Y)[] QuatreDirections = { (1, 0), (-1, 0), (0, 1), (0, -1) };

        /// <summary>
        /// D1b-309d : les cases d'où pousser le monstre en <paramref name="pousse"/> pour qu'il bute avant la fin de sa
        /// poussée (dégâts de poussée, le déclencheur PMD) et finisse collé à l'une des cases <paramref name="contre"/>.
        /// <paramref name="bloque"/> : les cases prises (le lanceur n'y est pas compté).
        /// </summary>
        internal static List<int> LanceursDePoussee(int pousse, ICollection<int> contre, ICollection<int> sol,
            ICollection<int> bloque)
        {
            var lanceurs = new List<int>();
            var (x, y) = MapGeometry.CellToPoint(pousse);
            foreach (var (dx, dy) in QuatreDirections)
            {
                int fin = pousse;
                bool bute = false;
                for (int k = 1; k <= PousseeCases; k++)
                {
                    int c = MapGeometry.PointToCell(x + k * dx, y + k * dy);
                    if (c < 0 || !sol.Contains(c) || bloque.Contains(c)) { bute = true; break; }
                    fin = c;
                }
                if (!bute || !contre.Any(t => MapGeometry.Distance(t, fin) == 1)) continue;
                for (int j = 1; j <= PousseePorteeMax; j++)
                {
                    int p = MapGeometry.PointToCell(x - j * dx, y - j * dy);
                    if (p < 0 || !sol.Contains(p)) break;
                    if (!bloque.Contains(p)) lanceurs.Add(p);
                }
            }
            return lanceurs;
        }

        private static void DonnerLeSort(Fighter joue, int sort, int grade)
        {
            if (!joue.SpellIds.Contains(sort)) joue.SpellIds.Add(sort);
            joue.SpellGrades[sort] = grade;
        }

        /// <summary>
        /// D1b-309d : pousser un monstre de <c>Pousser</c> pour qu'il bute et finisse collé à un monstre de <c>Contre</c>
        /// (Draguisla : un Cascasaure contre un autre ; Sam Sagaz : le Bolesh contre Sam). Le joueur marche jusqu'à une
        /// case d'où la poussée part, puis la lance. Personne à pousser (tous Indéplaçables) : il retire ses PA
        /// (<c>RetraitPA</c>) à celui qui est le plus près d'un autre, pour qu'au tour suivant il ne puisse plus lancer
        /// le sort qui le rend Indéplaçable. Rend vrai s'il a poussé.
        /// </summary>
        private static async Task<bool> PousserContreAsync(FightInstance combat, Fighter joue, List<Place> places,
            ManoeuvreMonstre plan, Func<bool> vif)
        {
            var sol = MapManager.GetFightWalkable(combat.ArenaMapId);
            if (sol == null || plan.Pousser == null) return false;
            var ennemis = combat.Enemigos(joue.Id).Where(f => f.IsAlive).ToList();
            var aPousser = ennemis.Where(f => plan.Pousser.Contains(f.MonsterId)).OrderBy(f => f.Id).ToList();
            var cibles = ennemis.Where(f => (plan.Contre ?? plan.Pousser).Contains(f.MonsterId)).ToList();
            if (aPousser.Count == 0 || cibles.Count == 0) return false;

            DonnerLeSort(joue, SortDePoussee, GradeDePoussee);
            var chemins = FightHandler.RejeuChemins(combat, joue);
            foreach (var m in aPousser.Where(f => !SpellStates.PinsInPlace(f)))
            {
                var bloque = combat.Todos.Where(f => f.IsAlive && f != m && f != joue && !f.EstaCargado)
                    .Select(f => f.CellId).ToHashSet();
                var contre = cibles.Where(t => t != m).Select(t => t.CellId).ToList();
                var lanceurs = LanceursDePoussee(m.CellId, contre, sol, bloque);
                int lanceur = lanceurs.Where(c => c == joue.CellId || chemins.ContainsKey(c))
                    .OrderBy(c => c == joue.CellId ? 0 : chemins[c].Count).ThenBy(c => c).FirstOrDefault(-1);
                if (lanceur < 0) continue;
                if (lanceur != joue.CellId && chemins[lanceur] is { Count: > 1 } chemin)
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
                if (joue.CellId != lanceur || !vif()) return false;
                await DansLaPlaceDe(places, joue.Id, () =>
                    FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(m.CellId, SortDePoussee)));
                return true;
            }

            if (plan.RetraitPA <= 0 || !vif()) return false;
            DonnerLeSort(joue, plan.RetraitPA, GradeDuRetraitPA);
            int PlusPres(Fighter f) => cibles.Where(t => t != f).Select(t => MapGeometry.Distance(t.CellId, f.CellId))
                .DefaultIfEmpty(999).Min();
            var vise = aPousser.OrderBy(PlusPres).ThenBy(f => f.Id).First();
            if (MapGeometry.Distance(joue.CellId, vise.CellId) > PorteeDuRetraitPA)
                await MarcherPourLaManoeuvreAsync(combat, joue, places,
                    sol.Where(c => MapGeometry.Distance(c, vise.CellId) is >= 1 and <= PorteeDuRetraitPA), null);
            if (vif())
                await DansLaPlaceDe(places, joue.Id, () =>
                    FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(vise.CellId, plan.RetraitPA)));
            return false;
        }

        private static int CorrigerLaVisee(FightInstance combat, Fighter joue, int visee)
        {
            if (FightHandler.CasillaConfundida(joue, visee, combat.RoundNumber) == visee) return visee;
            return Enumerable.Range(0, MapGeometry.MaxCells)
                .Where(c => FightHandler.CasillaConfundida(joue, c, combat.RoundNumber) == visee)
                .OrderBy(c => MapGeometry.Distance(joue.CellId, c)).FirstOrDefault(-1);
        }

        private static async Task MarcherPourLaManoeuvreAsync(FightInstance combat, Fighter joue, List<Place> places,
            IEnumerable<int> destinations, Func<int, bool>? sure)
        {
            var cases = destinations.Distinct().ToArray();
            if (cases.Length == 0) return;
            var chemin = FightHandler.RejeuChemins(combat, joue)
                .Where(p => sure == null || sure(p.Key))
                .OrderBy(p => cases.Min(c => MapGeometry.Distance(p.Key, c)))
                .ThenBy(p => p.Value.Count).ThenBy(p => p.Key).Select(p => p.Value).FirstOrDefault();
            if (chemin is { Count: > 1 })
                await DansLaPlaceDe(places, joue.Id, () =>
                    FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
        }

        private static bool EnPortee(int depuis, int visee, ManoeuvreMonstre plan)
        {
            int distance = MapGeometry.Distance(depuis, visee);
            return distance >= plan.PorteeMin && distance <= plan.PorteeMax;
        }

        /// <summary>Centres du Souffle, qui pousse d'une case autour de son centre vide.</summary>
        internal static List<int> CentresDePoussee(int pousse, int? cible, HashSet<int> sol, HashSet<int> occupes)
        {
            return MapGeometry.GetNeighbors(pousse).Where(c => sol.Contains(c) && !occupes.Contains(c))
                .Where(c =>
                {
                    var resultat = Zone.Push(c, c, pousse, 1, sol, occupes);
                    return cible is int cellule ? resultat.BlockerCell == cellule : resultat.ToCell != pousse;
                }).OrderBy(c => c).ToList();
        }
    }
}
