using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.World.Quests;

namespace Astresang.Server.Managers
{
    /// <summary>Un côté d'une carte.</summary>
    public enum CoteDeCarte { Aucun, Droite, Gauche, Haut, Bas }

    /// <summary>
    /// Ce que le client 3.6.10.11 sait de ses bords de carte (étape D1b-132, lot J08).
    /// </summary>
    /// <remarks>
    /// <para>Deux données du client. Ses voisines (<c>map_neighbours.json</c>) : c'est ce qu'il met dans le jqk, donc
    /// ce qui dit par quel côté il sort quand la case est dans un coin. Et les exceptions de son graphe du monde
    /// (« scroll action », <see cref="FichierExceptions"/>) : les bords où la carte à charger n'est pas celle qu'il
    /// demande, parfois selon la case quittée.</para>
    /// <para>Sans elles, un coin partait toujours de côté et les exceptions envoyaient vers une carte qui n'existe
    /// pas : le joueur restait au bord.</para>
    /// </remarks>
    internal static class BordsDeCarte
    {
        internal const string FichierExceptions = "map_scroll_exceptions_3.6.10.11.json";
        private const string FichierVoisines = "map_neighbours.json";

        internal readonly record struct SortieParException(long Vers, int[]? Cases, string? Condition = null);

        private static readonly Lazy<IReadOnlyDictionary<long, long[]>> VoisinesDuFichier =
            new(() => Lire(FichierVoisines, LireVoisines, new Dictionary<long, long[]>()));

        private static readonly Lazy<IReadOnlyDictionary<(long, CoteDeCarte), List<SortieParException>>> ExceptionsDuFichier =
            new(() => Lire(FichierExceptions, LireExceptions, new Dictionary<(long, CoteDeCarte), List<SortieParException>>()));

        /// <summary>Les côtés que touche une case : un ou deux (un coin).</summary>
        internal static List<CoteDeCarte> CotesDe(int cell)
        {
            var cotes = new List<CoteDeCarte>(2);
            if (!Astresang.World.Maps.MapGeometry.IsValid(cell)) return cotes;
            int rangee = cell / 14, colonne = cell % 14;
            if (colonne == 13) cotes.Add(CoteDeCarte.Droite);
            if (colonne == 0) cotes.Add(CoteDeCarte.Gauche);
            if (rangee <= 1) cotes.Add(CoteDeCarte.Haut);
            if (rangee >= 38) cotes.Add(CoteDeCarte.Bas);
            return cotes;
        }

        /// <summary>
        /// Le côté de la case que nomme la carte demandée, d'après les voisines du client ou MapScrolls ;
        /// <see cref="CoteDeCarte.Aucun"/> quand aucun des côtés de la case ne la nomme.
        /// </summary>
        internal static CoteDeCarte CoteDemande(long from, int cell, long asked, MapScrollAction? scroll,
                                                IReadOnlyDictionary<long, long[]>? voisines = null)
        {
            if (asked <= 0) return CoteDeCarte.Aucun;
            (voisines ?? VoisinesDuFichier.Value).TryGetValue(from, out var duClient);

            foreach (var cote in CotesDe(cell))
            {
                if (duClient != null && duClient[(int)cote - 1] == asked) return cote;
                long ecrite = scroll == null ? 0 : cote switch
                {
                    CoteDeCarte.Droite => scroll.RightMapId,
                    CoteDeCarte.Gauche => scroll.LeftMapId,
                    CoteDeCarte.Haut => scroll.TopMapId,
                    CoteDeCarte.Bas => scroll.BottomMapId,
                    _ => 0,
                };
                if (ecrite == asked) return cote;
            }
            return CoteDeCarte.Aucun;
        }

        /// <summary>
        /// La carte que le graphe du client impose depuis cette case. Une branche dont la condition
        /// est remplie prime sur le repli de la même case. Une exception de case prime sur celle du côté.
        /// </summary>
        internal static long Exception(long from, CoteDeCarte cote, int cell,
                                       IReadOnlyDictionary<(long, CoteDeCarte), List<SortieParException>>? exceptions = null,
                                       IQuestFacts? faits = null)
        {
            if (!(exceptions ?? ExceptionsDuFichier.Value).TryGetValue((from, cote), out var lignes)) return 0;

            long pourToutLeCote = 0;
            long pourCetteCase = 0;
            foreach (var ligne in lignes)
            {
                if (ligne.Cases == null)
                {
                    pourToutLeCote = ligne.Vers;
                    continue;
                }
                if (!ligne.Cases.Contains(cell)) continue;
                if (ligne.Condition == null)
                {
                    if (pourCetteCase == 0) pourCetteCase = ligne.Vers;
                    continue;
                }
                if (faits == null) continue;
                var verdict = QuestCriterion.Judge(ligne.Condition, faits);
                if (verdict.Met && verdict.FullyJudged && !verdict.Broke) return ligne.Vers;
            }
            return pourCetteCase != 0 ? pourCetteCase : pourToutLeCote;
        }

        /// <summary>
        /// Le résolveur complet d'un bord (relecture D1b-185, R2) : l'exception du graphe, sinon le repli général,
        /// passé par <see cref="GarderLaVariante"/>.
        /// </summary>
        internal static long Resoudre(long from, CoteDeCarte cote, int cell, Func<long> repli,
                                      IReadOnlyDictionary<(long, CoteDeCarte), List<SortieParException>>? exceptions = null,
                                      IQuestFacts? faits = null)
        {
            long forced = Exception(from, cote, cell, exceptions, faits);
            return forced != 0 ? forced : GarderLaVariante(from, cote, repli(), exceptions, faits);
        }

        /// <summary>
        /// Relecture D1b-185, R2 : une carte que le graphe ne donne que sous condition (le marais 134659 → 195301386
        /// seulement si l'objectif 14510 de la quête 2041 est fait, ou la quête finie) ne s'atteint pas par le repli
        /// général depuis une autre case du même bord. Condition remplie (et toute lue) : la carte reste ; sinon,
        /// la sortie sans condition des mêmes cases, ou celle du côté ; 0 s'il n'y en a pas (le joueur reste au bord).
        /// </summary>
        internal static long GarderLaVariante(long from, CoteDeCarte cote, long carte,
                                              IReadOnlyDictionary<(long, CoteDeCarte), List<SortieParException>>? exceptions = null,
                                              IQuestFacts? faits = null)
        {
            if (carte == 0 || !(exceptions ?? ExceptionsDuFichier.Value).TryGetValue((from, cote), out var lignes)) return carte;
            var variantes = lignes.Where(l => l.Condition != null && l.Vers == carte).ToList();
            if (variantes.Count == 0) return carte;
            if (faits != null)
            {
                foreach (var v in variantes)
                {
                    var verdict = QuestCriterion.Judge(v.Condition!, faits);
                    if (verdict.Met && verdict.FullyJudged && !verdict.Broke) return carte;
                }
            }
            foreach (var v in variantes)
            {
                var sans = lignes.FirstOrDefault(l => l.Condition == null && l.Vers != carte && l.Cases != null && v.Cases != null
                                                      && l.Cases.Intersect(v.Cases).Any());
                if (sans.Vers != 0) return sans.Vers;
            }
            return lignes.FirstOrDefault(l => l.Condition == null && l.Cases == null && l.Vers != carte).Vers;
        }

        /// <summary>Le côté d'en face : celui par lequel on entre sur la carte voisine.</summary>
        internal static CoteDeCarte Oppose(CoteDeCarte cote) => cote switch
        {
            CoteDeCarte.Droite => CoteDeCarte.Gauche,
            CoteDeCarte.Gauche => CoteDeCarte.Droite,
            CoteDeCarte.Haut => CoteDeCarte.Bas,
            CoteDeCarte.Bas => CoteDeCarte.Haut,
            _ => CoteDeCarte.Aucun,
        };

        /// <summary>
        /// Où poser qui entre par un bord (INV-345) : la case d'en face si elle est marchable ; sinon la plus proche
        /// pour l'œil (la distance des losanges, pas rangée et colonne brutes), sans quitter la partie de la carte qui
        /// touche le bord d'entrée. La mesure brute posait de l'autre côté d'un mur sur 23 cartes.
        /// </summary>
        /// <returns>-1 quand la carte n'a pas de cases.</returns>
        internal static int Arrivee(IReadOnlySet<int> marchables, int visee, CoteDeCarte entree)
        {
            if (marchables.Count == 0 || !Astresang.World.Maps.MapGeometry.IsValid(visee)) return -1;
            if (marchables.Contains(visee)) return visee;

            int auBord = PlusProche(marchables.Where(c => CotesDe(c).Contains(entree)), visee);
            if (auBord < 0) return PlusProche(marchables, visee);

            // La partie de la carte qui touche ce bord : huit voisines, comme la marche hors combat.
            var partie = new HashSet<int> { auBord };
            var aVoir = new Queue<int>();
            aVoir.Enqueue(auBord);
            while (aVoir.Count > 0)
            {
                var (x, y) = Astresang.World.Maps.MapGeometry.CellToPoint(aVoir.Dequeue());
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int voisine = Astresang.World.Maps.MapGeometry.PointToCell(x + dx, y + dy);
                        if (marchables.Contains(voisine) && partie.Add(voisine)) aVoir.Enqueue(voisine);
                    }
                }
            }
            return PlusProche(partie, visee);
        }

        private static int PlusProche(IEnumerable<int> cases, int visee)
        {
            var (x, y) = Astresang.World.Maps.MapGeometry.CellToPoint(visee);
            int choisie = -1;
            long courte = long.MaxValue;
            foreach (int c in cases)
            {
                if (!Astresang.World.Maps.MapGeometry.IsValid(c)) continue;
                var (u, v) = Astresang.World.Maps.MapGeometry.CellToPoint(c);
                long d = (long)(u - x) * (u - x) + (long)(v - y) * (v - y);
                if (d > courte || (d == courte && c >= choisie)) continue;
                courte = d;
                choisie = c;
            }
            return choisie;
        }

        /// <summary>Carte -> voisines, dans l'ordre de <see cref="CoteDeCarte"/> : droite, gauche, haut, bas.</summary>
        internal static Dictionary<long, long[]> LireVoisines(JsonElement racine)
        {
            string[] cles = { "right", "left", "top", "bottom" };
            var lues = new Dictionary<long, long[]>();
            foreach (var carte in racine.EnumerateObject())
            {
                if (!long.TryParse(carte.Name, out long id) || carte.Value.ValueKind != JsonValueKind.Object) continue;
                var quatre = new long[cles.Length];
                for (int i = 0; i < cles.Length; i++)
                {
                    if (carte.Value.TryGetProperty(cles[i], out var v) && v.TryGetInt64(out long voisine)) quatre[i] = voisine;
                }
                lues[id] = quatre;
            }
            return lues;
        }

        internal static Dictionary<(long, CoteDeCarte), List<SortieParException>> LireExceptions(JsonElement racine)
        {
            var lues = new Dictionary<(long, CoteDeCarte), List<SortieParException>>();
            if (!racine.TryGetProperty("exceptions", out var liste) || liste.ValueKind != JsonValueKind.Array) return lues;

            foreach (var ligne in liste.EnumerateArray())
            {
                var cote = ligne.GetProperty("side").GetString() switch
                {
                    "right" => CoteDeCarte.Droite,
                    "left" => CoteDeCarte.Gauche,
                    "top" => CoteDeCarte.Haut,
                    "bottom" => CoteDeCarte.Bas,
                    _ => CoteDeCarte.Aucun,
                };
                if (cote == CoteDeCarte.Aucun) continue;

                int[]? cases = ligne.TryGetProperty("cells", out var c) ? c.EnumerateArray().Select(x => x.GetInt32()).ToArray() : null;
                string? condition = null;
                if (ligne.TryGetProperty("criterion", out var critere))
                {
                    if (cases == null || critere.ValueKind != JsonValueKind.String) continue;
                    condition = critere.GetString();
                    if (string.IsNullOrWhiteSpace(condition)) continue;
                }
                var cle = (ligne.GetProperty("map").GetInt64(), cote);
                if (!lues.TryGetValue(cle, out var lignes)) lues[cle] = lignes = new List<SortieParException>();
                lignes.Add(new SortieParException(ligne.GetProperty("to").GetInt64(), cases, condition));
            }
            return lues;
        }

        /// <summary>Un fichier absent ou abîmé laisse les règles d'avant, sans empêcher de marcher.</summary>
        private static T Lire<T>(string fichier, Func<JsonElement, T> lire, T vide)
        {
            try
            {
                string chemin = Paths.Resolve(fichier);
                if (!File.Exists(chemin))
                {
                    Console.WriteLine($"[Déplacement] {chemin} manque : bords de carte sans cette donnée du client.");
                    return vide;
                }
                using var document = JsonDocument.Parse(File.ReadAllText(chemin));
                return lire(document.RootElement);
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
            {
                Console.WriteLine($"[Déplacement] {fichier} illisible : {ex.Message}");
                return vide;
            }
        }
    }
}
