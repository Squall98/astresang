using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Astresang.World.Maps;
using EffectSupport = Astresang.World.Combat.EffectSupport;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>Les réglages des bancs de balayage (banc\reglages.json) ; les valeurs d'ici sont des replis.</summary>
    public sealed class ReglagesBalayage
    {
        public long Carte { get; set; } = 143138823;
        public int CaseLanceur { get; set; } = 300;
        public int VieLanceur { get; set; } = 100000;
        public int VieMannequin { get; set; } = 1000000;
        public int VieManquantePourCent { get; set; }
        /// <summary>D1b-233 (C8) : 3 PM, sinon un retrait de PM (Plongée) n'a rien à retirer et le banc ne voit rien.</summary>
        public int PmMannequin { get; set; } = 3;
        public int Caracteristiques { get; set; } = 200;
        public int PaMinimum { get; set; } = 12;
        public int BonusInvocations { get; set; }
        public int Mannequin { get; set; } = 31;
        public int CasesParCible { get; set; } = 6;
        public int RondesApres { get; set; } = 2;
        public int RondesIa { get; set; } = 12;
        public bool JouerMecaniques { get; set; } = true;
        /// <summary>D1b-309b : poser le groupe réel du monstre (MapMobs de world.db) quand ses règles n'en donnent pas.</summary>
        public bool GroupeReel { get; set; }
        public int DelaiParCasS { get; set; } = 60;
        /// <summary>Relecture D1b-197 (M4) : borne du démarrage du travailleur (« pret ») et de l'inventaire.</summary>
        public int DelaiDemarrageS { get; set; } = 300;
        public int LignesDeDetail { get; set; } = 8;
        public int ToursSansRienPourCent { get; set; } = 50;
        public string[] MotifsErreur { get; set; } = { "Exception", "] Error", "!! Error", "] Erreur", "!! Erreur" };
        public string[] MotifsRefus { get; set; } = { "[Combat] Le sort", "[Triche]", "[PORTÉE]", "ne peut pas lancer d'invocation" };
        public string MotifEffetNonGere { get; set; } = "ne sait pas encore s'appliquer";

        /// <summary>D1b-233 : états qu'un sort peut vouloir sur sa cible (« A,E290 ») ; le premier demandé est posé au mannequin (états élémentaires de l'Huppermage).</summary>
        public int[] EtatsDeCibleAPoser { get; set; } = { 290, 291, 292, 293 };

        /// <summary>D1b-233 : le sort dont la ligne 2022 sert de rune du lanceur posée d'avance sous la cible (13673, rune de Glacier).</summary>
        public int SortDeLaRune { get; set; } = 13673;

        /// <summary>D1b-233 : le sort dont la ligne 1181 sert de portail du lanceur posé d'avance (14574, Portail).</summary>
        public int SortDuPortail { get; set; } = 14574;

        /// <summary>
        /// D1b-233 (lot k) : la créature à poser pour un sort qui la vise par son état sans nommer de modèle
        /// (« a,E256 » : l'arbre 5894 du Sadida, que Puissance Sylvestre et Influence Végétale transforment).
        /// </summary>
        public Dictionary<int, int> CreaturesParEtat { get; set; } = new() { [256] = 5894 };

        /// <summary>D1b-233 (lot k) : retrait PA et PM du lanceur à l'essai préparé, pour qu'un retrait ne soit pas tout esquivé (Plongée).</summary>
        public int RetraitDuLanceur { get; set; } = 100;
    }

    /// <summary>Un cas du banc des sorts : un sort, un grade.</summary>
    public sealed class CasDeSort
    {
        public string Id { get; set; } = "";
        public int Sort { get; set; }
        public int Grade { get; set; }
        public int Niveau { get; set; } = 1;
        public int Cout { get; set; }
        public int PorteeMin { get; set; }
        public int PorteeMax { get; set; }
        public bool EnLigne { get; set; }
        public bool EnDiagonale { get; set; }
        public bool CaseLibre { get; set; }
        public bool CaseOccupee { get; set; }

        /// <summary>Cible imposée pour un rejeu de diagnostic, sinon le banc conserve son ordre habituel.</summary>
        public string? Cible { get; set; }

        /// <summary>États que la condition du sort veut sur le lanceur.</summary>
        public int[] Etats { get; set; } = Array.Empty<int>();

        /// <summary>Ce que le grade doit forcément faire : « degats », « invocation ».</summary>
        public string[] Attendus { get; set; } = Array.Empty<string>();
    }

    /// <summary>Un cas du banc des monstres : un monstre, un grade.</summary>
    public sealed class CasDeMonstre
    {
        public string Id { get; set; } = "";
        public int Monstre { get; set; }
        public int Grade { get; set; } = 4;
    }

    /// <summary>Ce qu'un cas a donné : une ligne du fichier de sortie.</summary>
    public sealed class ResultatBalayage
    {
        public string Id { get; set; } = "";
        public string Verdict { get; set; } = "ok";
        public List<string> Causes { get; set; } = new();
        public string Cible { get; set; } = "";
        public List<string> Change { get; set; } = new();
        public List<string> Detail { get; set; } = new();
        public List<string> EffetsNonGeres { get; set; } = new();
        public string Fin { get; set; } = "";
        public int? RondeEtat56Leve { get; set; }
        /// <summary>D1b-309b : le groupe posé, quand le banc joue le groupe réel du monstre.</summary>
        public List<int>? Groupe { get; set; }
        public BilanMonstre? Bilan { get; set; }
        public List<BilanMonstre>? BilansIaComplementaires { get; set; }
        public long DureeMs { get; set; }

        public void Mauvais(string cause, string verdict = "ko")
        {
            Causes.Add(cause);
            if (verdict == "ko" || Verdict == "ok") Verdict = verdict;
        }
    }

    public static partial class BancRejeu
    {
        // ─── Banc des sorts (D1a-90) : un sort, un grade, contre un mannequin ───

        /// <summary>Charge les données des combats depuis la copie préparée par Astresang Rejeu.</summary>
        public static void DemarrerLeBancDesSorts(string dossierDuJournal)
        {
            FightHandler.SansControleDuJoueur = true;
            Reglages.ChargementReglages.Charger(false);
            MapManager.Initialize();
            MobSpawnManager.EnsureMonsterData();
            SpellTable.Initialize();
            EffectTable.Initialize();
            InfoMessages.Initialize();
            BrancherLeJournal(dossierDuJournal);
        }

        /// <summary>
        /// Le vrai moteur, une session comme celle d'un joueur : le lanceur porte ce seul sort, au niveau qui ouvre ce
        /// grade, et le lance sur la première cible permise (mannequin, lui, allié, case vide). Ce banc prouve qu'un
        /// grade part et change quelque chose ; pas que le montant est juste, ni que le jeu l'affiche.
        /// </summary>
        /// <remarks>
        /// D1b-233 (C6 Osamodas/Steamer/Xélor, correction 1 Sadida/Sram/Roublard, une part de C4 Huppermage) : un sort qui
        /// vise SA créature (la Tourelle du Steamer, la Lance du Forgelance, le Cadran du Xélor, l'arbre ou la poupée du
        /// Sadida, la bombe du Roublard : « a,F5836,… », « a,P,F7139 », « a,F5894,e256 ») ne trouvait personne : le banc ne
        /// pose qu'un lanceur, un allié et un mannequin. S'il n'a rien vu, le cas est rejoué une fois avec cette créature
        /// posée comme invocation du lanceur et visée. Un cas qui a vu quelque chose n'est jamais rejoué. Le second essai
        /// ne garde que ce qu'il mesure : OK s'il voit le sort agir, KO s'il trouve un vrai défaut ; sinon le premier reste.
        /// </remarks>
        public static async Task<ResultatBalayage> BalayerUnSortAsync(CasDeSort cas, ReglagesBalayage r)
        {
            var res = await BalayerUnePasseAsync(cas, r, null);
            if (cas.Cible != null || !res.Causes.Contains("sans-effet-visible")) return res;
            var scene = CreatureVoulue(cas.Sort, cas.Grade, Invocable);
            if (scene is { } voulue)
            {
                var bis = await BalayerUnePasseAsync(cas, r, voulue);
                if (bis.Verdict == "ok" || (bis.Verdict == "ko" && !bis.Causes.Contains("lancer-refuse")))
                {
                    bis.Detail.Insert(0, $"second essai avec sa créature {voulue.Modele} posée par le banc (le premier, sur « {res.Cible} », ne changeait rien)");
                    return bis;
                }
                res.Detail.Add($"second essai avec sa créature {voulue.Modele} : {bis.Verdict} ({string.Join(", ", bis.Causes)})");
            }

            // D1b-233 (lot k) : un essai préparé, une visée après l'autre, avec ce que les lignes du grade attendent
            var prep = Preparer(cas, r.CreaturesParEtat);
            scene ??= CreatureParEtat(cas.Sort, cas.Grade, r.CreaturesParEtat, Invocable);
            bool versLAllie = TerrainDuSort(cas.Sort, cas.Grade, r.EtatsDeCibleAPoser).VersLAllie;
            foreach (string genre in GenresPrepares(cas, scene != null, versLAllie))
            {
                var ter = await BalayerUnePasseAsync(cas, r, scene, prep, genre);
                if (ter.Verdict == "ok" || (ter.Verdict == "ko" && !ter.Causes.Any(c => c is "lancer-refuse" or "degats-absents" or "invocation-absente")))
                {
                    ter.Detail.Insert(0, $"essai préparé, visée « {genre} » (les essais d'avant ne changeaient rien)");
                    return ter;
                }
            }
            res.Detail.Add($"essai préparé ({prep.Resume()}) : rien de plus");
            return res;
        }

        // ─── D1b-233 (lot k) : l'essai préparé ───

        /// <summary>
        /// Ce que l'essai préparé met en place, lu dans les lignes du grade et des sorts qu'il fait lancer (trois
        /// niveaux) : un état que le lanceur doit porter (« *E5488 », « C,E5262 »), un état que la cible doit porter
        /// (« A,E516 » sur le mannequin, « a,E4157 » sur l'allié), la condition du sort jugée avant de poser ses états,
        /// le lanceur qui porte vraiment le mannequin pour un lancer (51), l'envoûtement à raccourcir sur le lanceur
        /// (1075 sur « C »), les cibles à mi-vie pour un soin d'un sort lancé. Un état que la chaîne pose ou retire
        /// elle-même (950, 951) n'est jamais posé d'avance : ce qu'elle en fait est ce qu'il faut voir.
        /// </summary>
        internal sealed record Preparation(int EtatDuLanceur, int EtatDuMannequin, int EtatDeLAllie, bool EtatAussiSurLeLanceur,
                                           bool Porte, bool EnvoutementSurLeLanceur, bool MiVie)
        {
            public string Resume()
            {
                var l = new List<string>();
                if (EtatDuLanceur != 0) l.Add($"état {EtatDuLanceur} au lanceur");
                if (EtatDuMannequin != 0) l.Add($"état {EtatDuMannequin} au mannequin");
                if (EtatDeLAllie != 0) l.Add($"état {EtatDeLAllie} à l'allié");
                if (Porte) l.Add("mannequin porté");
                if (EnvoutementSurLeLanceur) l.Add("envoûtement au lanceur");
                if (MiVie) l.Add("mi-vie");
                l.Add("condition d'abord, sans esquive, visées au loin");
                return string.Join(", ", l);
            }
        }

        /// <summary>Une ligne de la chaîne d'un grade : sa profondeur, et si c'est le lanceur du banc qui la lance.</summary>
        internal readonly record struct Maillon(SpellEffect Ligne, int Profondeur, bool DuLanceur, int Parent);

        /// <summary>Les effets par lesquels le lanceur lance lui-même le sort fils (1160, 2960) ; « C » sur un autre le dit aussi.</summary>
        private static readonly HashSet<int> RelanceParLeLanceur = new() { EffectSupport.TriggerSpell, 2960 };

        /// <summary>Les lignes du grade et des sorts qu'il fait lancer, trois niveaux au plus, chaque sort une fois.</summary>
        internal static List<Maillon> Chaine(int sort, int grade)
        {
            var fuera = new List<Maillon>();
            var vus = new HashSet<(int, int)>();
            var file = new Queue<(int S, int G, int P, bool Lanceur, int Parent)>();
            file.Enqueue((sort, grade, 0, true, 0));
            while (file.Count > 0)
            {
                var (s, g, p, duLanceur, parent) = file.Dequeue();
                if (p > 3 || !vus.Add((s, Math.Max(1, g)))) continue;
                foreach (var e in SpellEffects.De(s, g))
                {
                    fuera.Add(new Maillon(e, p, duLanceur, parent));
                    if (EffectEngine.EsDeLaFamiliaDeSublanzar(e.EffectId) && e.DiceNum > 0)
                        file.Enqueue((e.DiceNum, Math.Max(1, e.DiceSide), p + 1,
                            duLanceur && (RelanceParLeLanceur.Contains(e.EffectId) || Jetons(e).Contains("C")), e.EffectId));
                }
            }
            return fuera;
        }

        private static string[] Jetons(SpellEffect e) => (e.TargetMask ?? "").Split(',').Select(t => t.Trim()).ToArray();

        private static IEnumerable<int> Nombres(string[] jetons, string prefixe)
            => jetons.Where(t => t.Length > prefixe.Length && t.StartsWith(prefixe, StringComparison.Ordinal)
                                 && int.TryParse(t.AsSpan(prefixe.Length), out _))
                     .Select(t => int.Parse(t.AsSpan(prefixe.Length)));

        internal static Preparation Preparer(CasDeSort cas, IReadOnlyDictionary<int, int> creaturesParEtat)
        {
            var chaine = Chaine(cas.Sort, cas.Grade);
            // ce que la chaîne pose ou retire elle-même, et ce que le banc pose autrement (portage, créature, cas)
            // un état que le grade pose lui-même, ou que la chaîne pose et retire, est ce que la chaîne doit faire
            // (Perception pose 2415, Flair pose et retire 496) ; une carte que l'Écaflip tire plus loin ne l'est pas
            var poses = chaine.Where(m => m.Ligne.EffectId == 950).Select(m => m.Ligne.Value).ToHashSet();
            var retires = chaine.Where(m => m.Ligne.EffectId == 951).Select(m => m.Ligne.Value).ToHashSet();
            var exclus = new HashSet<int>(chaine.Where(m => m.Profondeur == 0 && m.Ligne.EffectId == 950).Select(m => m.Ligne.Value))
            {
                EffectSupport.CarryingState, EffectSupport.CarriedState,
            };
            exclus.UnionWith(poses.Intersect(retires));
            exclus.UnionWith(creaturesParEtat.Keys);
            exclus.UnionWith(cas.Etats);
            int Premier(Func<Maillon, IEnumerable<int>> lire)
                => chaine.Where(m => m.DuLanceur).SelectMany(lire).FirstOrDefault(n => n > 0 && !exclus.Contains(n));

            int lanceur = Premier(m =>
            {
                var t = Jetons(m.Ligne);
                return Nombres(t, "*E").Concat(t.Contains("C") ? Nombres(t, "E") : Enumerable.Empty<int>());
            });
            int mannequin = Premier(m => Jetons(m.Ligne) is var t && t.Contains("A") ? Nombres(t, "E") : Enumerable.Empty<int>());
            bool Allie(string[] t) => !t.Contains("C") && (t.Contains("a") || t.Contains("g"));
            int allie = Premier(m => Jetons(m.Ligne) is var t && Allie(t) ? Nombres(t, "E") : Enumerable.Empty<int>());
            bool aussiLanceur = allie != 0 && chaine.Any(m => m.DuLanceur && Jetons(m.Ligne) is var t && t.Contains("a")
                                                              && Nombres(t, "E").Contains(allie));

            bool porte = cas.Etats.Contains(EffectSupport.CarryingState)
                         && SpellEffects.De(cas.Sort, cas.Grade).Any(e => e.EffectId == EffectSupport.Throw);
            bool envoutement = chaine.Any(m => m.DuLanceur && m.Ligne.EffectId == AcortaLosEfectos && Jetons(m.Ligne).Contains("C"));
            bool miVie = chaine.Any(m => m.DuLanceur && Soins.Contains(m.Ligne.EffectId));
            return new Preparation(lanceur, mannequin, allie, aussiLanceur, porte, envoutement, miVie);
        }

        /// <summary>
        /// D1b-233 (lot k) : la créature qu'un sort vise par son état, sans nommer de modèle (« a,E256 » : l'arbre du
        /// Sadida que Puissance Sylvestre et Influence Végétale transforment) ; le modèle vient des réglages.
        /// </summary>
        internal static Scene? CreatureParEtat(int sort, int grade, IReadOnlyDictionary<int, int> creaturesParEtat, Func<int, bool> invocable)
        {
            foreach (var e in SpellEffects.De(sort, grade))
            {
                var t = Jetons(e);
                if (!t.Contains("a") && !t.Contains("g")) continue;
                foreach (int etat in Nombres(t, "E"))
                    if (creaturesParEtat.TryGetValue(etat, out int modele) && invocable(modele))
                        return new Scene(modele, new[] { etat });
            }
            return null;
        }

        /// <summary>Les visées de l'essai préparé, une à la fois : sa créature d'abord, puis l'ennemi (l'allié avant lui pour un sort qui ne vise que son camp), soi, la case vide.</summary>
        internal static IEnumerable<string> GenresPrepares(CasDeSort cas, bool creature, bool versLAllie = false)
        {
            if (creature) yield return "creature";
            if (cas.CaseLibre) { yield return "vide"; yield break; }
            if (cas.PorteeMax < 1) { yield return "moi"; yield break; }
            if (versLAllie) yield return "allie";
            yield return "ennemi";
            if (cas.PorteeMin == 0) yield return "moi";
            if (!versLAllie) yield return "allie";
            if (!cas.CaseOccupee) yield return "vide";
        }

        /// <summary>
        /// Une case de la zone des lignes choisies autour de la case visée, à deux pas d'elle si possible, hors des
        /// cases prises ; null si leur zone n'en a pas. Les lignes des sorts lancés sur la case visée (2794, 2960) comptent.
        /// </summary>
        internal static int? DansLaZone(IEnumerable<SpellEffect> lignes, int lanceur, int visee, ICollection<int> sol,
                                        IEnumerable<int> prises, Func<string[], bool> vise)
        {
            var exclues = new HashSet<int>(prises);
            var cases = lignes.Where(e => vise(Jetons(e)))
                              .SelectMany(e => EffectEngine.CasillasDelEfecto(e, lanceur, visee))
                              .Where(c => !exclues.Contains(c) && sol.Contains(c)).Distinct()
                              .OrderBy(c => Math.Abs(MapGeometry.Distance(c, visee) - 2)).ThenBy(c => c).ToList();
            return cases.Count > 0 ? cases[0] : null;
        }

        /// <summary>L'essai préparé : les états lus, le mannequin porté, un lanceur dont les retraits ne s'esquivent pas.</summary>
        private static void PreparerLesCombattants(Preparation prep, Fighter lanceur, Fighter allie, Fighter mannequin,
                                                   ReglagesBalayage r, ResultatBalayage res)
        {
            void Poser(Fighter f, int etat, string qui)
            {
                if (etat == 0 || f.Buffs.TieneEstado(etat)) return;
                f.Buffs.PonerEstado(etat);
                res.Detail.Add($"préparé : état {etat} sur {qui}");
            }
            Poser(lanceur, prep.EtatDuLanceur, "le lanceur");
            Poser(mannequin, prep.EtatDuMannequin, "le mannequin");
            Poser(allie, prep.EtatDeLAllie, "l'allié");
            if (prep.EtatAussiSurLeLanceur) Poser(lanceur, prep.EtatDeLAllie, "le lanceur");
            if (prep.Porte && lanceur.Buffs.TieneEstado(EffectSupport.CarryingState) && lanceur.Carrying == 0)
            {
                mannequin.CarriedBy = lanceur.Id;
                lanceur.Carrying = mannequin.Id;
                mannequin.Buffs.PonerEstado(EffectSupport.CarriedState);
                res.Detail.Add("préparé : le lanceur porte le mannequin");
            }
            lanceur.Otras[EffectEngine.RetiraPA] = r.RetraitDuLanceur;
            lanceur.Otras[EffectEngine.RetiraPM] = r.RetraitDuLanceur;
        }

        /// <summary>
        /// L'essai préparé : chacun dans la zone des lignes qui le visent autour de la case visée (la créature dans
        /// celle des lignes qui la nomment, le mannequin dans celle des « A », l'allié dans celle des « a »/« g »),
        /// à deux pas si possible ; le mannequin porté reste sur la case du lanceur.
        /// </summary>
        private static void PlacerPourLEssaiPrepare(Preparation prep, string genre, int visee, int centre, List<int> sol,
                                                    List<SpellEffect> surLaCase, Fighter lanceur, Fighter allie,
                                                    Fighter mannequin, Fighter? creature, Scene? scene)
        {
            int autour = genre == "moi" ? centre : visee;
            if (creature != null && scene is { } s && genre != "creature")
                creature.CellId = DansLaZone(surLaCase, centre, autour, sol, new[] { centre, visee },
                                             t => Nombres(t, "F").Contains(s.Modele)) ?? creature.CellId;
            var prises = new List<int> { centre, visee };
            if (creature != null) prises.Add(creature.CellId);
            if (prep.Porte && mannequin.CarriedBy == lanceur.Id) mannequin.CellId = centre;
            else if (genre is "allie" or "creature" || (genre == "vide" && SurLaLigne(surLaCase, centre, visee, sol) == null))
                mannequin.CellId = DansLaZone(surLaCase, centre, autour, sol, prises.Append(allie.CellId), t => t.Contains("A")) ?? mannequin.CellId;
            if (mannequin.CarriedBy != lanceur.Id) prises.Add(mannequin.CellId);
            if (genre != "allie")
                allie.CellId = DansLaZone(surLaCase, centre, autour, sol, prises,
                                          t => !t.Contains("C") && (t.Contains("a") || t.Contains("g"))) ?? allie.CellId;
            // aucun ne partage une case avec un autre
            var vus = new HashSet<int> { centre };
            if (genre == "vide") vus.Add(visee);
            foreach (var f in new[] { creature, mannequin, allie })
            {
                if (f == null || f.CarriedBy == lanceur.Id) continue;
                if (!vus.Add(f.CellId))
                {
                    int libre = sol.Where(c => !vus.Contains(c)).OrderByDescending(c => MapGeometry.Distance(c, centre)).ThenBy(c => c).First();
                    f.CellId = libre;
                    vus.Add(libre);
                }
            }
        }

        /// <summary>Les lignes lancées sur la case visée : celles du grade et des sorts qu'il y fait lancer (2794, 2960).</summary>
        private static List<SpellEffect> LignesSurLaCase(int sort, int grade)
        {
            var lignes = SpellEffects.De(sort, grade).ToList();
            foreach (var e in lignes.ToList())
                if (e.EffectId is 2794 or 2960 && e.DiceNum > 0 && e.DiceNum != sort)
                    lignes.AddRange(SpellEffects.De(e.DiceNum, Math.Max(1, e.DiceSide)));
            return lignes;
        }

        private static bool Invocable(int modele) => Summons.De(modele, 1) != null;

        /// <summary>La créature qu'un sort vise dans son camp : son modèle et les états que la même ligne lui demande.</summary>
        internal readonly record struct Scene(int Modele, int[] Etats);

        /// <summary>
        /// D1b-233 : la créature du lanceur qu'une ligne du grade, ou d'un sort qu'il lance directement, nomme dans son
        /// camp (« a » ou « g » avec « F n ») ; les lignes immédiates d'abord. Un F d'un modèle absent (F50000, F99999 :
        /// les lignes d'affichage) ne compte pas, ni un « f » (« pas ce modèle »), ni une créature du camp d'en face.
        /// </summary>
        internal static Scene? CreatureVoulue(int sort, int grade, Func<int, bool> invocable)
        {
            var lignes = SpellEffects.De(sort, grade).ToList();
            foreach (var e in lignes.ToList())
                if (EffectEngine.EsDeLaFamiliaDeSublanzar(e.EffectId) && e.DiceNum > 0 && e.DiceNum != sort)
                    lignes.AddRange(SpellEffects.De(e.DiceNum, Math.Max(1, e.DiceSide)));
            return MiseEnScene(lignes, invocable);
        }

        internal static Scene? MiseEnScene(IEnumerable<SpellEffect> effets, Func<int, bool> invocable)
        {
            static bool Immediate(SpellEffect e) => e.Disparadores().Any(t => string.Equals(t, EffectEngine.AlLanzar, StringComparison.OrdinalIgnoreCase));
            foreach (var e in effets.OrderBy(e => Immediate(e) ? 0 : 1))
            {
                var t = (e.TargetMask ?? "").Split(',').Select(x => x.Trim()).ToArray();
                if (!t.Contains("a") && !t.Contains("g")) continue;
                int[] Nombres(char l) => t.Where(x => x.Length > 1 && x[0] == l && int.TryParse(x.AsSpan(1), out _))
                                          .Select(x => int.Parse(x.AsSpan(1))).ToArray();
                int modele = Nombres('F').FirstOrDefault(invocable);
                if (modele != 0) return new Scene(modele, Nombres('E'));
            }
            return null;
        }

        /// <summary>La créature posée comme invocation du lanceur : immobile, sans sort, solide comme le mannequin.</summary>
        private static Fighter? PoserLaCreature(FightInstance combat, Fighter lanceur, Scene scene, ReglagesBalayage r)
        {
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (scene.Modele, 0) });
            if (groupe == null) return null;
            var f = FightHandler.BuildMonsterFighter(groupe.Members[0], combat.SiguienteIdDeInvocado(), -1);
            f.SpellIds.Clear();
            f.JuegaTurno = false;
            f.SummonCost = 0;   // le banc ne juge pas la limite (C1) : sa créature ne prend pas la place du sort
            f.MaxHP = f.CurrentHP = r.VieMannequin;
            f.MaxMP = f.CurrentMP = r.PmMannequin;
            combat.Invocar(f, lanceur);
            foreach (int etat in scene.Etats) f.Buffs.PonerEstado(etat);
            return f;
        }

        private static async Task<ResultatBalayage> BalayerUnePasseAsync(CasDeSort cas, ReglagesBalayage r, Scene? scene,
                                                                       Preparation? prep = null, string? seul = null)
        {
            var res = new ResultatBalayage { Id = cas.Id };
            int ouvert = SpellTable.GradeFor(cas.Sort, cas.Niveau);
            if (ouvert != cas.Grade)
            {
                res.Mauvais("grade-inatteignable", "a-voir");
                res.Detail.Add($"niveau {cas.Niveau} : grade {ouvert} au lieu de {cas.Grade}");
                return res;
            }

            long id = 900000 + ++_essais;
            var combat = new FightInstance(id, r.Carte, MapManager.ResolveArenaMapId(r.Carte));
            var sol = MapManager.GetFightWalkable(combat.ArenaMapId)?.ToList() ?? new List<int>();
            if (sol.Count == 0) { res.Mauvais("arene-sans-case", "banc"); return res; }
            combat.GeneratePlacementCells(sol);

            var lanceur = DeBanc(id * 10 + 1, cas, r, 5000);
            // D1b-233 (C1) : une créature qui coûte 2 ou 3 places (Ventritofu 2, Craquolosse 3) part avec la place
            // qu'elle coûte ; en jeu, Cortège Sauvage (+2/+3) ou l'équipement la donne. Le banc prouve que le sort part,
            // il ne juge pas la limite (le bot et le jeu s'en chargent) : ni plus ni moins que le coût.
            int place = Math.Max(r.BonusInvocations, CapaciteVoulue(cas.Sort, cas.Grade) - FightHandler.BasePlayerSummonLimit);
            lanceur.Otras[FightHandler.CaracteristicaDeInvocaciones] = place;
            if (place > r.BonusInvocations)
                res.Detail.Add($"capacité d'invocation portée à {place + FightHandler.BasePlayerSummonLimit} (coût de la créature)");
            var allie = DeBanc(id * 10 + 2, cas, r, 1);
            combat.AddPlayer(lanceur);
            combat.AddPlayer(allie);
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (r.Mannequin, 0) });
            if (groupe == null) { res.Mauvais("mannequin-absent", "banc"); return res; }
            var mannequin = FightHandler.BuildMonsterFighter(groupe.Members[0], -1, combat.RedPlacementCells[0]);
            mannequin.SpellIds.Clear();
            mannequin.MaxHP = r.VieMannequin;
            mannequin.CurrentHP = VieDeDepart(r.VieMannequin, r.VieManquantePourCent);
            mannequin.Initiative = 0;
            mannequin.MaxMP = mannequin.CurrentMP = r.PmMannequin;
            combat.AddMonster(mannequin);
            combat.StartFight();

            var places = new List<Place>();
            bool fini = false;
            Action<FightInstance, bool> aLaFin = (f, _) => { if (f == combat) { fini = true; Lacher(places); } };
            FightEvents.Acaba += aLaFin;
            try
            {
                places.Add(await Place.AsseoirAsync(lanceur, combat));
                places.Add(await Place.AsseoirAsync(allie, combat));
                FightHandler.RejeuInstaller(combat);
                PorterLaClasse(lanceur, cas);
                await PasifsEtConduitesAsync(combat, places);
                combat.Dado = new DadoDeCombate(cas.Sort);
                FightEvents.AvisarEmpieza(combat);

                if (!await AttendreLeTourAsync(combat, places, lanceur, () => fini)) { res.Mauvais("tour-jamais-venu", "banc"); return res; }
                // D1b-233 (lot k) : à l'essai préparé, les états du cas ne sont posés que si la condition du sort ne
                // tient pas déjà (Karcham et Chamrak : le Pandawa Sobre peut les lancer, et porte au lieu de lancer)
                if (prep == null || !SpellCriteria.Allows(lanceur, cas.Sort, cas.Grade))
                    foreach (int etat in cas.Etats) lanceur.Buffs.PonerEstado(etat);
                if (prep != null) PreparerLesCombattants(prep, lanceur, allie, mannequin, r, res);
                // D1b-233 (C8) : un soin sur quelqu'un à pleine vie ne change rien ; à mi-vie, il se voit (Secourisme, 3002)
                if (Soigne(cas.Sort, cas.Grade) || prep?.MiVie == true)
                    foreach (var f in new[] { lanceur, allie, mannequin }) f.CurrentHP = Math.Max(1, Math.Min(f.CurrentHP, f.MaxHP / 2));

                int centre = sol.OrderBy(c => MapGeometry.Distance(c, r.CaseLanceur)).First();
                bool enArriere = RameneEnArriere(cas.Sort, cas.Grade);
                // D1b-233 (C4 Huppermage/Éliotrope) : le terrain que le sort attend, posé avant l'empreinte « avant »
                var terrain = TerrainDuSort(cas.Sort, cas.Grade, r.EtatsDeCibleAPoser);
                PreparerLeTerrain(combat, terrain, lanceur, allie, mannequin, sol, centre, r, res, prep?.EnvoutementSurLeLanceur == true);
                Fighter? creature = null;
                if (scene is { } voulue && (creature = PoserLaCreature(combat, lanceur, voulue, r)) == null)
                {
                    res.Mauvais("creature-absente", "banc");
                    return res;
                }
                Glifo? rune = null;
                var refus = new List<string>();
                Dictionary<string, string>? avant = null;
                int combattantsAvant = 0;
                int vieDuMannequinAvant = 0, bouclierDuMannequinAvant = 0;
                using var observation = new BancEffetsSort(combat, lanceur, cas.Sort);
                var visees = seul == null ? Visees(cas, r, sol, centre, terrain.VersLAllie, creature != null)
                                          : VisesPreparees(cas, r, sol, centre, seul);
                var surLaCase = LignesSurLaCase(cas.Sort, cas.Grade);
                foreach (var (genre, visee) in visees)
                {
                    var loin = sol.Where(c => c != centre && c != visee)
                                  .OrderByDescending(c => MapGeometry.Distance(c, centre)).ThenBy(c => c).Take(3).ToList();
                    lanceur.CellId = centre;
                    var effetsDuGrade = SpellEffects.De(cas.Sort, cas.Grade);
                    mannequin.CellId = genre == "ennemi" ? CaseTouchee(effetsDuGrade, centre, visee, sol)
                                     : genre == "moi" ? CaseAutourDuLanceur(effetsDuGrade, centre, sol) ?? loin[0]
                                     : genre == "creature" ? Voisine(visee, sol, new[] { centre }) ?? loin[0]
                                     : genre == "vide" ? SurLaLigne(effetsDuGrade, centre, visee, sol) ?? loin[0]
                                     : loin[0];
                    allie.CellId = genre == "allie" ? visee : loin[1];
                    // sa créature : sur la case visée, ou collée au lanceur pour un sort lancé sur soi
                    if (creature != null)
                        creature.CellId = genre == "creature" ? visee
                                        : Voisine(centre, sol, new[] { centre, mannequin.CellId, allie.CellId }) ?? loin[2];
                    if (prep != null) PlacerPourLEssaiPrepare(prep, genre, visee, centre, sol, surLaCase, lanceur, allie, mannequin, creature, scene);
                    var poses = creature != null ? new[] { lanceur, allie, mannequin, creature } : new[] { lanceur, allie, mannequin };
                    if (enArriere) DonnerUnPasse(poses, sol);
                    if (terrain.Rune)
                    {
                        if (rune != null) combat.Glifos.Remove(rune);
                        rune = PoserUneRune(combat, lanceur, genre == "allie" ? allie.CellId : mannequin.CellId, r.SortDeLaRune);
                    }
                    lanceur.CurrentAP = lanceur.MaxAP;
                    avant = BancEffetsSort.Empreinte(combat, lanceur.Id, cas.Sort);
                    combattantsAvant = BancEffetsSort.Combattants(combat).Count();
                    vieDuMannequinAvant = mannequin.CurrentHP;
                    bouclierDuMannequinAvant = mannequin.PuntosDeEscudo;

                    var sortie = Console.Out;
                    var capture = new StringWriter();
                    Console.SetOut(new DeuxSorties(sortie, capture));
                    try
                    {
                        await DansLaPlaceDe(places, lanceur.Id, () =>
                            FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(visee, cas.Sort)));
                    }
                    finally { Console.SetOut(sortie); }

                    if (observation.Lancer.HasValue) { res.Cible = genre; break; }
                    refus.AddRange(capture.ToString().Split('\n').Where(l => r.MotifsRefus.Any(l.Contains)).Select(l => l.Trim()));
                }
                if (observation.Lancer is not { } lancer)
                {
                    res.Mauvais("lancer-refuse");
                    res.Detail.AddRange(refus.Distinct().Reverse().Take(r.LignesDeDetail));
                    return res;
                }

                var apres = BancEffetsSort.Empreinte(combat, lanceur.Id, cas.Sort, lancer.CostePa);
                var changements = BancEffetsSort.Ecarts(avant!, apres).ToList();
                // la rune du banc qui n'a pas servi s'en va : partie seule au début d'un tour, elle serait comptée au sort
                if (rune != null) combat.Glifos.Remove(rune);
                if (cas.Attendus.Contains("degats") && res.Cible == "ennemi"
                    && mannequin.CurrentHP >= vieDuMannequinAvant && mannequin.PuntosDeEscudo >= bouclierDuMannequinAvant)
                {
                    res.Mauvais("degats-absents");
                }
                if (cas.Attendus.Contains("invocation") && BancEffetsSort.Combattants(combat).Count() <= combattantsAvant)
                    res.Mauvais("invocation-absente");

                // ce qui attend un début de tour (poisons, glyphes, retardements) doit passer sans planter
                int limite = combat.RoundNumber + r.RondesApres;
                int gardeFou = r.RondesApres * 40;
                while (!fini && combat.RoundNumber < limite && gardeFou-- > 0)
                {
                    if (combat.FinPendiente != 0) await DansLaPlaceDe(places, null, () => FightHandler.RejeuFinirSiPendienteAsync(combat));
                    else if (combat.TurnAwaitingConfirmation) await DansLaPlaceDe(places, null, () => FightHandler.ConfirmAsync(SessionContext.Current.Stream!));
                    else
                    {
                        var joue = combat.CurrentFighter!;
                        if (joue.IsMonster && !joue.EsInvocado) break;
                        await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
                    }
                }
                if (!fini && combat.RoundNumber < limite) res.Mauvais("tours-bloques");
                // Les PA/PM récupérés et les expirations ordinaires du tour ne prouvent rien sur ce lancer.
                // Les effets en attente sont dans l'empreinte immédiate. Les événements métier relèvent
                // les dégâts, soins, retraits et déplacements réellement survenus, attribués au lanceur.
                changements.AddRange(observation.Effets);
                res.Change.AddRange(changements.Distinct().Take(r.LignesDeDetail));
                if (changements.Count == 0) res.Mauvais("sans-effet-visible", "a-voir");
                return res;
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                combat.CancelTurnTimer();
                FightHandler.RejeuRetirer(combat);
                Lacher(places);
                foreach (var p in places) p.Dispose();
            }
        }

        private static Fighter DeBanc(long id, CasDeSort cas, ReglagesBalayage r, int initiative)
        {
            int pa = Math.Max(r.PaMinimum, cas.Cout);
            var f = new Fighter
            {
                Id = id, Name = "Banc" + id, Level = cas.Niveau, Initiative = initiative,
                MaxHP = r.VieLanceur, CurrentHP = VieDeDepart(r.VieLanceur, r.VieManquantePourCent), MaxAP = pa, CurrentAP = pa,
                MaxMP = 6, CurrentMP = 6,
                Strength = r.Caracteristiques, Intelligence = r.Caracteristiques, Chance = r.Caracteristiques, Agility = r.Caracteristiques,
            };
            f.SpellIds.Add(cas.Sort);
            f.SpellGrades[cas.Sort] = cas.Grade;
            return f;
        }

        /// <summary>
        /// Étape D1b-247 : le lanceur d'un sort de classe porte ce que sa classe porte dans un vrai combat, posé
        /// comme FightHandler le pose (les sorts initiaux de ses choix, puis le passif au grade de son niveau), et la
        /// cascade d'avant le premier tour les lance. Sans eux, le Pandawa du banc n'était ni Sobre (3531) ni Saoul
        /// (498) : « La Chopine de Pandawa » (12830 → 32177 → 24037) ne l'avait pas rendu Sobre, et tous ses sorts
        /// dont les lignes exigent l'un ou l'autre (« *E3531 », « *E498 » sur le lanceur) ne faisaient rien.
        /// </summary>
        internal static void PorterLaClasse(Fighter lanceur, CasDeSort cas)
        {
            var paire = SpellTable.PairOf(cas.Sort);
            int classe = paire?.BreedId ?? 0;
            int passif = ClassPassives.PassiveOf(classe);
            if (classe <= 0 || passif == 0) return;
            // D1b-233 (C5 Huppermage/Éliotrope) : la barre d'un vrai personnage de ce niveau, avec CE sort dans sa paire,
            // comme FightHandler passe FightSpellLayout. Avec le seul sort lancé, l'Éliotrope n'avait ni Portail (sort
            // initial 24955, état 3737) ni Errance (24956, état 3738) : les lignes *E3737/*E3738 d'Exil ne partaient pas.
            var barre = SpellTable.KnownFor(classe, cas.Niveau, new Dictionary<int, int> { [paire!.Id] = cas.Sort })
                .Select(k => k.SpellId == cas.Sort ? (k.SpellId, cas.Grade) : (k.SpellId, k.Grade)).ToList();
            if (!barre.Any(k => k.Item1 == cas.Sort)) barre.Add((cas.Sort, cas.Grade));
            foreach (var (sort, grade) in ClassPassives.ForFight(classe, barre))
            {
                if (sort != passif) lanceur.Buffs.PonerActitud(sort, grade);
            }
            lanceur.Buffs.PonerActitud(passif, ClassPassives.PassiveGrade(passif, cas.Niveau));
        }

        /// <summary>
        /// D1b-233 (C1) : la place que ce grade prend en un lancer, comptée comme le contrôle d'avant paiement
        /// (FightHandler.TryPayCastCostAsync) : la somme des summonCost des invocations immédiates. Une ligne tirée au
        /// sort (l'Arakne 80/20) ne part qu'une fois : des lignes tirées, la plus chère compte. Zéro s'il n'invoque rien.
        /// </summary>
        internal static int CapaciteVoulue(int sort, int grade)
        {
            int sures = 0, tiree = 0;
            foreach (var e in SpellEffects.De(sort, grade))
            {
                if (!EffectEngine.EsInvocacion(e.EffectId) || e.DiceNum <= 0) continue;
                if (!e.Disparadores().Any(t => string.Equals(t, EffectEngine.AlLanzar, StringComparison.OrdinalIgnoreCase))) continue;
                int cout = Summons.De(e.DiceNum, 1)?.SummonCost ?? 1;
                if (e.Probabilidad > 0) tiree = Math.Max(tiree, cout);
                else sures += cout;
            }
            return sures + tiree;
        }

        /// <summary>Ce qu'un grade attend sur le terrain pour faire quelque chose (D1b-233).</summary>
        internal sealed record Terrain(int EtatSurLaCible, bool Rune, bool Portail, bool Envoutement, bool VersLAllie);

        private const int AcortaLosEfectos = 1075;

        /// <summary>
        /// D1b-233 (C4 Huppermage/Éliotrope) : le banc lançait sur un terrain vide. Les sorts de l'Huppermage veulent la
        /// cible dans un état élémentaire (« A,E290 » à « A,E293 » : Polarité, Propagation, Drain) ou une rune du lanceur
        /// à déclencher (2023 : Runification, Manifestation, Prisme, Surcharge) ; Interruption désactive des portails ;
        /// Conjuration raccourcit des envoûtements (1075). Lu dans le grade et les sorts qu'il lance, trois niveaux au
        /// plus, lignes du serveur seulement (SpellEffects.De a déjà retiré celles du client). Un grade dont aucune ligne
        /// ne vise un ennemi mais qui vise un allié (Bouclier Élémentaire, Contribution) s'essaie d'abord sur l'allié.
        /// </summary>
        internal static Terrain TerrainDuSort(int sort, int grade, IReadOnlyCollection<int> etatsPossibles)
        {
            int etat = 0;
            bool rune = false, portail = false, envoutement = false;
            var vus = new HashSet<(int, int)>();
            void Lire(int s, int g, int profondeur)
            {
                if (profondeur > 3 || !vus.Add((s, g))) return;
                foreach (var e in SpellEffects.De(s, g))
                {
                    foreach (var t in (e.TargetMask ?? "").Split(','))
                    {
                        string m = t.Trim();
                        if (etat == 0 && m.Length > 1 && m[0] == 'E' && int.TryParse(m.AsSpan(1), out int n)
                            && etatsPossibles.Contains(n)) etat = n;
                    }
                    if (e.EffectId == EffectEngine.ActivaLasRunas) rune = true;
                    if (e.EffectId is Astresang.World.Combat.EffectSupport.DisablePortal
                        or Astresang.World.Combat.EffectSupport.UsePortal
                        or Astresang.World.Combat.EffectSupport.RemovePortalsOnCell) portail = true;
                    if (e.EffectId == AcortaLosEfectos) envoutement = true;
                    if (EffectEngine.EsDeLaFamiliaDeSublanzar(e.EffectId) && e.DiceNum > 0)
                        Lire(e.DiceNum, Math.Max(1, e.DiceSide), profondeur + 1);
                }
            }
            Lire(sort, grade, 0);
            var lignes = SpellEffects.De(sort, grade);
            bool Vise(SpellEffect e, params string[] qui) => (e.TargetMask ?? "").Split(',').Any(t => qui.Contains(t.Trim()));
            bool versLAllie = !lignes.Any(e => Vise(e, "A", "I", "J", "L", "M")) && lignes.Any(e => Vise(e, "a", "g"));
            return new Terrain(etat, rune, portail, envoutement, versLAllie);
        }

        /// <summary>
        /// D1b-233 (C4) : pose ce que <see cref="TerrainDuSort"/> demande et le note au détail : l'état élémentaire sur le
        /// mannequin, un envoûtement de l'allié à raccourcir sur lui, un portail du lanceur au loin. Ce qu'un vrai
        /// combat aurait mis là ; tout est posé avant l'empreinte « avant », seul ce que le lancer change compte.
        /// </summary>
        private static void PreparerLeTerrain(FightInstance combat, Terrain terrain, Fighter lanceur, Fighter allie,
                                              Fighter mannequin, List<int> sol, int centre, ReglagesBalayage r, ResultatBalayage res,
                                              bool envoutementSurLeLanceur = false)
        {
            if (terrain.EtatSurLaCible != 0)
            {
                mannequin.Buffs.PonerEstado(terrain.EtatSurLaCible);
                res.Detail.Add($"terrain : état {terrain.EtatSurLaCible} sur le mannequin");
            }
            if (terrain.Envoutement)
            {
                // D1b-233 (lot k) : un 1075 sur « C » raccourcit ce que porte le lanceur (Lait de Bambou)
                var porteur = envoutementSurLeLanceur ? lanceur : mannequin;
                porteur.Buffs.Poner(new Buff
                {
                    EffectId = 125, Dispellable = 1, Quien = allie.Id, Disparador = EffectEngine.AlLanzar,
                    EmpiezaEnRonda = combat.RoundNumber, CaducaEnRonda = combat.RoundNumber + 3,
                }, combat.SiguienteEmbrujo);
                res.Detail.Add($"terrain : un envoûtement de 3 rondes sur {(envoutementSurLeLanceur ? "le lanceur" : "le mannequin")}");
            }
            if (terrain.Portail)
            {
                var pose = SpellEffects.De(r.SortDuPortail, 1).FirstOrDefault(e => e.EffectId == Astresang.World.Combat.EffectSupport.PlacePortal);
                int ou = sol.Where(c => c != centre).OrderByDescending(c => MapGeometry.Distance(c, centre)).ThenBy(c => c).Skip(2).FirstOrDefault(-1);
                if (pose != null && ou >= 0 && Portails.Poser(combat, lanceur, r.SortDuPortail, 1, pose, ou, sousCombattant: false).Pose != null)
                    res.Detail.Add($"terrain : un portail du lanceur case {ou}");
            }
            if (terrain.Rune) res.Detail.Add("terrain : une rune du lanceur sous la cible");
        }

        /// <summary>D1b-233 (C4) : une rune du lanceur, copiée de la ligne 2022 du sort des réglages, sous cette case.</summary>
        internal static Glifo? PoserUneRune(FightInstance combat, Fighter lanceur, int cellule, int sortDeLaRune)
        {
            var fila = SpellEffects.De(sortDeLaRune, 1).FirstOrDefault(e => e.EffectId == 2022);
            if (fila == null || fila.DiceNum <= 0) return null;
            var rune = combat.Poner(new Glifo(lanceur.Id, new List<int> { cellule }, fila.DiceNum, Math.Max(1, fila.DiceSide),
                fila.Value, combat.RoundNumber + 2, fila.TargetMask, Disparo.AlPisarYAlEmpezar));
            rune.Centro = cellule;
            rune.HechizoQueLoPuso = sortDeLaRune;
            rune.Tipo = 2022;
            return rune;
        }

        /// <summary>Renvoie à la case d'avant le dernier pas (1100), du début du tour (1099), du début du combat (784).</summary>
        private static readonly int[] EnArriere = { 784, 1099, 1100 };

        /// <summary>D1b-233 (C7) : le grade, ou un sort qu'il lance (deux niveaux), renvoie quelqu'un à une case d'avant.</summary>
        internal static bool RameneEnArriere(int sort, int grade)
        {
            bool Lire(int s, int g, int profondeur) => SpellEffects.De(s, g).Any(e => EnArriere.Contains(e.EffectId)
                || (profondeur < 2 && EffectEngine.EsDeLaFamiliaDeSublanzar(e.EffectId) && e.DiceNum > 0 && e.DiceNum != s
                    && Lire(e.DiceNum, Math.Max(1, e.DiceSide), profondeur + 1)));
            return Lire(sort, grade, 0);
        }

        /// <summary>
        /// D1b-233 (C7) : le banc pose ses combattants par CellId, sans passé : ni case d'avant, ni case de début de
        /// tour ou de combat autre que celle où ils sont. Rembobinage (1099) et Raulebaque (1100) les renvoyaient sur
        /// place, à raison. Chacun vient maintenant d'une case libre à deux pas, comme s'il avait marché jusque-là.
        /// </summary>
        internal static void DonnerUnPasse(IReadOnlyList<Fighter> combattants, ICollection<int> sol)
        {
            var prises = new HashSet<int>(combattants.Select(f => f.CellId));
            foreach (var f in combattants)
            {
                int ici = f.CellId;
                int avant = sol.Where(c => MapGeometry.Distance(c, ici) == 2 && !prises.Contains(c)).OrderBy(c => c).DefaultIfEmpty(-1).First();
                if (avant < 0) continue;
                prises.Add(avant);
                f.CellId = avant;
                f.MoverA(ici);
                f.CasillaAlEmpezarTurno = avant;
                f.CasillaAlEmpezarCombate = avant;
            }
        }

        /// <summary>Les soins que le banc sait reconnaître : fixes, par élément, sans bonus, en pour cent de la vie.</summary>
        private static readonly HashSet<int> Soins = new()
        {
            Astresang.World.Combat.EffectSupport.HealWithoutElement, Astresang.World.Combat.EffectSupport.FireHeal,
            EffectEngine.CuraSinBonos, Astresang.World.Combat.EffectSupport.HealWithoutBoost,
            Astresang.World.Combat.EffectSupport.HealPercent, 2998, 2999, 3000, 3001,
            Astresang.World.Combat.EffectSupport.BestElementHeal,
        };

        /// <summary>D1b-233 (C8) : le grade soigne au lancer.</summary>
        internal static bool Soigne(int sort, int grade) => SpellEffects.De(sort, grade).Any(e => Soins.Contains(e.EffectId));

        private static int VieDeDepart(int maximum, int vieManquantePourCent)
            => (int)Math.Max(1, (long)maximum * (100 - Math.Clamp(vieManquantePourCent, 0, 100)) / 100);

        private static async Task<bool> AttendreLeTourAsync(FightInstance combat, List<Place> places, Fighter qui, Func<bool> fini)
        {
            for (int i = 0; i < 60 && !fini(); i++)
            {
                if (combat.TurnAwaitingConfirmation)
                {
                    await DansLaPlaceDe(places, null, () => FightHandler.ConfirmAsync(SessionContext.Current.Stream!));
                    continue;
                }
                var joue = combat.CurrentFighter!;
                if (joue == qui) return true;
                if (joue.IsMonster) return false;
                await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
            }
            return false;
        }

        /// <summary>
        /// Où poser le mannequin pour la case visée : elle-même si une zone du grade la couvre ; sinon (anneau O,
        /// croix Q, cercle à rayon intérieur, qui excluent leur centre) la première case marchable que la zone touche,
        /// hors de celle du lanceur. Sans cela le banc lançait à côté du mannequin et notait « dégâts absents » (D1a-90).
        /// </summary>
        internal static int CaseTouchee(IReadOnlyList<SpellEffect> effets, int lanceur, int visee, ICollection<int> sol)
        {
            // les zones des dégâts d'abord : un bonus ou une invocation sur la case visée ne dit pas où frappe le sort
            var degats = effets.Where(e => EffectEngine.EsDeDano(e.EffectId)).ToList();
            if (degats.Count > 0) effets = degats;
            var zones = effets.Select(e => EffectEngine.CasillasDelEfecto(e, lanceur, visee)).ToList();
            if (zones.Count == 0 || zones.Any(z => z.Contains(visee))) return visee;
            foreach (var z in zones)
                foreach (int c in z)
                    if (c != lanceur && sol.Contains(c)) return c;
            return visee;
        }

        /// <summary>
        /// D1b-233 (C4 des diagnostics Osamodas et Huppermage) : où poser le mannequin quand le sort se lance sur soi.
        /// Une case de la zone qui frappe, pousse, attire ou vise un ennemi (« A »), à deux pas si possible (une
        /// attirance n'a rien à tirer sur une case collée), jamais celle du lanceur ; null si la zone ne touche que lui.
        /// Mis au loin, le mannequin n'était dans aucun anneau, carré ni croix autour du lanceur (Glacier, Ydra, Dard
        /// Moklès, Libération, Foudroiement de Grunob) et tout ce qui se compte « par ennemi dans la zone » valait zéro.
        /// </summary>
        internal static int? CaseAutourDuLanceur(IReadOnlyList<SpellEffect> effets, int lanceur, ICollection<int> sol)
        {
            static bool VersLEnnemi(SpellEffect e) => (e.TargetMask ?? "").Split(',').Any(t => t.Trim() == "A");
            var utiles = effets.Where(e => EffectEngine.EsDeDano(e.EffectId) || e.EffectId is 5 or 6 || VersLEnnemi(e)).ToList();
            if (utiles.Count == 0) utiles = effets.ToList();
            var cases = utiles.SelectMany(e => EffectEngine.CasillasDelEfecto(e, lanceur, lanceur))
                              .Where(c => c != lanceur && sol.Contains(c)).Distinct()
                              .OrderBy(c => Math.Abs(MapGeometry.Distance(c, lanceur) - 2)).ThenBy(c => c).ToList();
            return cases.Count > 0 ? cases[0] : null;
        }

        /// <summary>Les cibles à essayer, dans l'ordre : (genre, case).</summary>
        /// <summary>
        /// D1b-233 (correction 2 Sadida/Sram/Roublard) : un sort visé sur une case vide qui pousse (783) ou attire (1043)
        /// « jusqu'à la case visée » déplace le premier combattant sur la ligne du lanceur : avant la case pour la poussée,
        /// au-delà pour l'attirance. Le mannequin, mis au loin, n'y était jamais (Peur). Null : pas un tel sort, ou pas de
        /// case marchable sur la ligne.
        /// </summary>
        internal static int? SurLaLigne(IReadOnlyList<SpellEffect> effets, int lanceur, int visee, ICollection<int> sol)
        {
            bool pousse = effets.Any(e => e.EffectId == Astresang.World.Combat.EffectSupport.PushToTargetCell);
            bool tire = effets.Any(e => e.EffectId == Astresang.World.Combat.EffectSupport.PullToTargetCell);
            if (!pousse && !tire) return null;
            int c = Zone.FirstCellOnTheLine(lanceur, visee, beyond: tire && !pousse, x => x != visee && x != lanceur && sol.Contains(x));
            return c >= 0 ? c : null;
        }

        /// <summary>Une case marchable collée à celle-ci, hors de celles déjà prises ; null s'il n'y en a pas.</summary>
        internal static int? Voisine(int cellule, ICollection<int> sol, IEnumerable<int> prises)
        {
            var exclues = new HashSet<int>(prises) { cellule };
            var c = sol.Where(x => !exclues.Contains(x) && MapGeometry.Distance(x, cellule) == 1).OrderBy(x => x).ToList();
            return c.Count > 0 ? c[0] : null;
        }

        /// <summary>Les cases à portée que le banc essaie, de directions différentes, des plus proches aux plus loin.</summary>
        private static List<int> CasesAPortee(CasDeSort cas, ReglagesBalayage r, List<int> sol, int centre)
        {
            var (x, y) = MapGeometry.CellToPoint(centre);
            bool Alignee(int c)
            {
                if (!cas.EnLigne && !cas.EnDiagonale) return true;
                var (a, b) = MapGeometry.CellToPoint(c);
                return (cas.EnLigne && (a == x || b == y)) || (cas.EnDiagonale && Math.Abs(a - x) == Math.Abs(b - y));
            }

            int min = Math.Max(1, cas.PorteeMin), max = Math.Max(min, cas.PorteeMax);
            // D1b-248 : la portée d'un sort en diagonale se compte en pas de diagonale, comme au serveur.
            int Portee(int c) => Securite.Controles.PorteeEnDiagonale.Mesurer(cas.EnDiagonale, centre, c);
            var cases = cas.PorteeMax >= 1
                ? sol.Where(c => c != centre && Portee(c) >= min && Portee(c) <= max && Alignee(c))
                     .OrderBy(c => MapGeometry.Distance(c, centre)).ThenBy(c => c).ToList()
                : new List<int>();
            // des cases de directions différentes : un obstacle ne cache pas tout
            int pas = Math.Max(1, Math.Min(4, cases.Count / Math.Max(1, r.CasesParCible)));
            return cases.Where((_, i) => i % pas == 0).Take(r.CasesParCible).ToList();
        }

        /// <summary>
        /// D1b-233 (lot k) : les visées d'un seul genre pour l'essai préparé, les plus loin d'abord : une attirance ou un
        /// recul de trois n'a rien à faire sur une cible collée (Convergence).
        /// </summary>
        private static IEnumerable<(string, int)> VisesPreparees(CasDeSort cas, ReglagesBalayage r, List<int> sol, int centre, string genre)
        {
            if (genre == "moi") { if (cas.PorteeMin == 0) yield return (genre, centre); yield break; }
            var cases = CasesAPortee(cas, r, sol, centre);
            for (int i = cases.Count - 1; i >= 0; i--) yield return (genre, cases[i]);
        }

        private static IEnumerable<(string, int)> Visees(CasDeSort cas, ReglagesBalayage r, List<int> sol, int centre,
                                                         bool versLAllie = false, bool surSaCreature = false)
        {
            var cases = CasesAPortee(cas, r, sol, centre);
            bool surSoi = cas.PorteeMin == 0;
            // D1b-233 : le second essai vise sa créature, posée sur la case visée ; lancé sur soi, elle est collée au lanceur
            if (surSaCreature)
            {
                foreach (int c in cases) yield return ("creature", c);
                if (surSoi || cas.PorteeMax < 1) yield return ("moi", centre);
                yield break;
            }
            string[] ordre = cas.CaseLibre ? new[] { "vide" }
                           : cas.PorteeMax < 1 ? new[] { "moi" }
                           : cas.Attendus.Contains("invocation") ? new[] { "vide", "ennemi", "moi", "allie" }
                           : versLAllie ? new[] { "allie", "moi", "ennemi", "vide" }
                           : new[]{ "ennemi", "moi", "allie", "vide" };
            foreach (string genre in ordre)
            {
                if (cas.Cible != null && genre != cas.Cible) continue;
                if (genre == "moi") { if (surSoi) yield return (genre, centre); continue; }
                foreach (int c in cases) yield return (genre, c);
            }
        }

        // ─── Banc des monstres (D1a-90) : un combat par monstre ───

        /// <summary>
        /// Deux essais : l'IA du monstre contre un joueur qui le frappe peu (ce qu'elle fait en douze rondes), puis le
        /// même monstre contre le joueur des donjons (le combat peut-il finir ?). Le joueur est gonflé : c'est le banc,
        /// pas l'équilibre.
        /// </summary>
        public static async Task<ResultatBalayage> BalayerUnMonstreAsync(CasDeMonstre cas, ReglagesBalayage r)
        {
            var res = new ResultatBalayage { Id = cas.Id };
            var bilans = await EssaiIaAsync(cas.Monstre, "frappe", r.RondesIa, cas.Grade);
            var b = bilans.FirstOrDefault(x => x.Monstre == cas.Monstre);
            if (b == null) { res.Mauvais("monstre-non-compose"); return res; }
            res.Bilan = b;
            if (b.SansDonnees.Count > 0) res.Mauvais("sort-sans-donnees");
            if (b.Tours == 0) res.Mauvais("ne-joue-jamais");
            else if (b.ToursSansRien * 100 > b.Tours * r.ToursSansRienPourCent) res.Mauvais("tours-sans-rien", "a-voir");
            if (b.CoupsLances == 0 && b.JamaisLances.Values.Any(v => v.StartsWith("coup"))) res.Mauvais("ne-frappe-jamais", "a-voir");
            if (res.Causes.Any(c => c is "tours-sans-rien" or "ne-frappe-jamais"))
            {
                res.BilansIaComplementaires = new();
                foreach (string profil in new[] { "loin", "contact" })
                {
                    var autre = (await EssaiIaAsync(cas.Monstre, profil, r.RondesIa, cas.Grade)).FirstOrDefault(x => x.Monstre == cas.Monstre);
                    if (autre != null) res.BilansIaComplementaires.Add(autre);
                }
            }

            var plan = r.JouerMecaniques ? ManoeuvresMonstres.Value.GetValueOrDefault(cas.Monstre) : null;
            var groupe = new List<(int, int)> { (cas.Monstre, cas.Grade) };
            if (plan?.Renforts != null) groupe.AddRange(plan.Renforts.Select(m => (m, cas.Grade)));
            else if (r.GroupeReel)
            {
                res.Groupe = GroupeReel(cas.Monstre);
                groupe = res.Groupe.Select(m => (m, cas.Grade)).ToList();
            }
            res.Cible = plan?.Geste ?? "";
            long n = await JouerUnEssaiAsync(groupe, null, duel: false, abandon: false, annuler: false,
                solide: true, auBout: true, joueurs: JoueursPour(plan), manoeuvre: plan,
                graine: cas.Monstre, balayage: res);
            if (n == 0) { res.Mauvais("monstre-non-compose"); return res; }
            res.Fin = _fin;
            if (_fin.StartsWith("PAS GAGNÉ")) res.Mauvais("combat-ne-finit-pas", "a-voir");
            return res;
        }

        // ─── Un cas, entouré : erreurs et effets que le moteur ne sait pas faire ───

        public static async Task<ResultatBalayage> EntourerAsync(string id, ReglagesBalayage r, Func<Task<ResultatBalayage>> jouer)
        {
            var avant = EffetsInconnus();
            var sortie = Console.Out;
            var capture = new StringWriter();
            var chrono = System.Diagnostics.Stopwatch.StartNew();
            ResultatBalayage res;
            Console.SetOut(new DeuxSorties(sortie, capture));
            try
            {
                res = await jouer();
            }
            catch (Exception ex)
            {
                res = new ResultatBalayage { Id = id };
                res.Mauvais("exception");
                res.Detail.AddRange(ex.ToString().Split('\n').Take(r.LignesDeDetail).Select(l => l.Trim()));
            }
            finally { Console.SetOut(sortie); }

            var lignes = capture.ToString().Split('\n');
            var erreurs = lignes.Where(l => r.MotifsErreur.Any(l.Contains)).Select(l => l.Trim()).Distinct().ToList();
            if (erreurs.Count > 0)
            {
                res.Mauvais("erreur-au-journal");
                res.Detail.AddRange(erreurs.Take(r.LignesDeDetail));
            }
            foreach (var (cle, fois) in EffetsInconnus())
            {
                if (!avant.TryGetValue(cle, out long deja) || fois > deja) res.EffetsNonGeres.Add(cle);
            }
            if (res.EffetsNonGeres.Count > 0)
            {
                res.Mauvais("effet-non-gere");
                res.Detail.AddRange(lignes.Where(l => l.Contains(r.MotifEffetNonGere)).Select(l => l.Trim()).Distinct().Take(r.LignesDeDetail));
            }
            res.DureeMs = chrono.ElapsedMilliseconds;
            return res;
        }

        private static Dictionary<string, long> EffetsInconnus()
        {
            // ActionsNonGerees n'a pas de lecture publique de ses lignes en mémoire
            var d = (IDictionary)typeof(ActionsNonGerees).GetField("_filas", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            return d.Values.Cast<ActionsNonGerees.Fila>().Where(f => f.Tipo == ActionsNonGerees.Tipo.Efecto)
                    .GroupBy(f => f.Clave).ToDictionary(g => g.Key, g => g.Sum(f => f.Veces));
        }

        private sealed class DeuxSorties : TextWriter
        {
            private readonly TextWriter _une, _autre;
            public DeuxSorties(TextWriter une, TextWriter autre) { _une = une; _autre = TextWriter.Synchronized(autre); }
            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
            public override void Write(char value) { _une.Write(value); _autre.Write(value); }
            public override void Write(string? value) { _une.Write(value); _autre.Write(value); }
            public override void WriteLine(string? value) { _une.WriteLine(value); _autre.WriteLine(value); }
        }

        // ─── L'inventaire : ce que le serveur a vraiment chargé (pour les fabriques de fiches) ───

        public static async Task<string> InventaireAsync()
        {
            var parCarte = (IDictionary)typeof(Npcs).GetField("_byMap", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var sansArbre = typeof(NpcHandler).GetMethod("SinArbolEscrito", BindingFlags.NonPublic | BindingFlags.Static);
            var pnj = new List<object>();
            var vendus = new HashSet<int>();

            // Les répliques dépendent de la session : celle d'un personnage tout neuf, sans quête ni objet.
            long id = 900000 + ++_essais;
            var combat = new FightInstance(id, 143138823, MapManager.ResolveArenaMapId(143138823));
            using var place = await Place.AsseoirAsync(JoueurDEssai(id * 10 + 1), combat);
            place.Session.State.IsInFight = false;
            place.Session.State.FightId = 0;
            using (SessionContext.Push(place.Session))
            {
                foreach (DictionaryEntry e in parCarte)
                {
                    foreach (var s in (IEnumerable<Npcs.Spawn>)e.Value!)
                    {
                        var t = Npcs.TemplateOf(s.NpcId);
                        var d = NpcDialogues.For(s.NpcId, s.MapId);
                        long[] repli = Array.Empty<long>(), porte = Array.Empty<long>();
                        try
                        {
                            if (d == null && t != null && sansArbre != null) repli = (long[])sansArbre.Invoke(null, new object[] { t })!;
                            porte = DungeonHandler.DoorReplies(s.NpcId, s.MapId);
                        }
                        catch (Exception ex) { Console.WriteLine($"[Inventaire] PNJ {s.NpcId} : {ex.Message}"); }
                        var vend = NpcShops.CatalogueOf(s.NpcId);
                        vendus.UnionWith(vend);
                        var options = DungeonDoor.For(s.NpcId);
                        pnj.Add(new
                        {
                            carte = s.MapId, id = s.ContextualId, pnj = s.NpcId, @case = s.Cell, actions = t?.Actions ?? Array.Empty<int>(),
                            message = t?.DialogMessageId ?? 0, repliques = t?.Replies ?? Array.Empty<long>(), repli, porte,
                            banque = Ajouts.Banque.Banque.RepliquesDuBanquier(s.NpcId),
                            gardien = new { cle = options.Key, trousseau = options.Keyring },
                            ouverture = d?.First()?.Message ?? 0,
                            arbre = d?.Lines.Select(l => new
                            {
                                message = l.Message,
                                choix = l.Choices.Select(c => new
                                {
                                    reponse = c.Reply, suite = c.Next, quete = c.StartsQuest, carte = c.TeleportsTo, achat = c.BuysItem,
                                }),
                            }),
                            vend,
                            jeton = vend.Count == 0 || TokenShops.Of(s.NpcId) is not { } boutique ? null : new
                            {
                                objet = boutique.TokenGid, prix = vend.ToDictionary(g => g.ToString(), g => TokenShops.PriceOf(boutique, g)),
                            },
                        });
                    }
                }
            }

            var contenu = new
            {
                pnj,
                prix = vendus.ToDictionary(g => g.ToString(), g => NpcShops.PriceOf(g)),
                donjons = DungeonManager.All.Values.OrderBy(d => d.Id).Select(d => new
                {
                    id = d.Id, nom = d.Name, niveau = d.MinLevel, entree = d.EntranceMapId, sortie = d.ExitMapId,
                    premiere = d.FirstRoom, salles = d.Rooms, boss = d.Bosses, trousseau = d.OnKeyring,
                    requis = d.Required.Select(x => new { objet = x.Item1, nombre = x.Item2 }),
                    vagues = d.Rooms.Where(s => Vagues.DeLaCarte(s) != null),
                }),
            };
            return JsonSerializer.Serialize(contenu);
        }
    }
}
