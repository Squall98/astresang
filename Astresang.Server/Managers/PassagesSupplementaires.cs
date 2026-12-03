using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.World.Quests;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-256 (cartes sans entrée) : les passages du graphe du monde du client 3.6.10.11 que le catalogue de
    /// D1b-132 laissait de côté, et que l'officiel ouvre (liste <c>supplements</c> de
    /// <see cref="ClientGraphFile"/>, fabriquée par <c>developpement\D1b-256-cartes\essais\scripts\passages_256.py</c>).
    /// </summary>
    /// <remarks>
    /// <para>Trois sortes, qu'une ligne peut cumuler :</para>
    /// <list type="bullet">
    /// <item><c>criterion</c> : la condition du client (quêtes, niveau, objet porté seulement : PL, Qa, Qf, Qo, Qc, PO),
    /// jugée à chaque passage comme les bords à condition (<see cref="BordsDeCarte"/>) : ouverte seulement si elle est
    /// remplie et toute lue. Une condition faite d'autres lettres n'est pas dans la liste : le passage reste fermé.</item>
    /// <item><c>bySkill</c> : un élément qui mène à une carte différente par compétence (ascenseur du laboratoire des
    /// Routes Rocailleuses, salle des arènes de Goultard) ; indexé par (carte, élément, compétence).</item>
    /// <item><c>assumedLanding</c> : le graphe ne donne pas de passage de retour ; la case d'arrivée est supposée
    /// (case libre la plus proche du centre de la carte).</item>
    /// </list>
    /// <para>Une ligne <c>oneWay</c> mène à une partie du monde d'où aucun zaap ne se rejoint à pied : elle n'est
    /// chargée que si le réglage <see cref="ReglageSensUnique"/> est allumé (éteint par défaut, voie sûre).</para>
    /// <para>Rien ici ne remplace un passage déjà posé (base, fait à la main, parcours des donjons) : un élément ou une
    /// case déjà pris garde le sien.</para>
    /// <para>Étape D1b-233w : une arrivée supposée qui tombait dans une partie de la carte d'arrivée sans aucune sortie
    /// (ni porte, ni passage au sol, ni case de changement de carte du client) est remplacée par la case de
    /// <see cref="FichierArrivees"/> : une ancienne donnée du repo (a), à côté du passage de retour (b), ou la case libre
    /// la plus proche du centre de la partie qui a une sortie (c, toujours « supposée »). Le fichier est fabriqué par la
    /// mesure de <c>developpement\D1b-233-etapes-bloquees\essais\arrivees\mesurer.py</c>.</para>
    /// </remarks>
    public static partial class TeleportManager
    {
        /// <summary>Charger les passages à sens unique du graphe du client (lus au démarrage).</summary>
        public const string ReglageSensUnique = "passages.sens_unique";

        /// <summary>Étape D1b-233w : les arrivées supposées corrigées (dans <c>content/</c>).</summary>
        public const string FichierArrivees = "interactives/arrivees-supposees.json";

        /// <summary>Une arrivée corrigée : la case et sa famille (a, b ou c).</summary>
        internal readonly record struct ArriveeCorrigee(int Case, string Famille);

        /// <summary>La clé d'une ligne : carte, élément (-1 au sol), case de départ, carte d'arrivée.</summary>
        internal readonly record struct CleArrivee(long Carte, int Element, int Case, long Vers);

        private static IReadOnlyDictionary<(long MapId, int ElementId, int SkillId), InteractiveTeleport> _parCompetence =
            new Dictionary<(long, int, int), InteractiveTeleport>();

        /// <summary>Les passages par compétence (un élément, une carte par compétence).</summary>
        public static IEnumerable<InteractiveTeleport> ParCompetence => _parCompetence.Values;

        /// <summary>Le passage d'un élément pour cette compétence, sinon celui de l'élément.</summary>
        public static bool TryGet(long mapId, int elementId, int skillId, out InteractiveTeleport route)
        {
            if (_parCompetence.TryGetValue((mapId, elementId, skillId), out route!)) return true;
            return TryGet(mapId, elementId, out route);
        }

        private static bool SensUniqueAllume()
        {
            try { return Reglages.ReglagesServeur.Booleen(ReglageSensUnique); }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Le passage est-il ouvert au personnage de la session ? Sans condition : oui. Avec : remplie et toute lue
        /// (les quêtes du journal, le niveau, les objets portés).
        /// </summary>
        public static bool PassageOuvert(InteractiveTeleport route)
        {
            if (string.IsNullOrWhiteSpace(route.Criterion)) return true;
            var journal = Quests.Log;
            if (journal == null) return false;
            return ConditionRemplie(route.Criterion, new Quests.FaitsAvecObjets(journal, Quests.ObjetsPortes));
        }

        /// <summary>La règle du passage à condition, sur des faits donnés (pour les tests).</summary>
        internal static bool ConditionRemplie(string criterion, IQuestFacts faits)
        {
            var verdict = QuestCriterion.Judge(criterion, faits);
            return verdict.Met && verdict.FullyJudged && !verdict.Broke;
        }

        private static void AppliquerLesSupplements(Dictionary<(long, int), InteractiveTeleport> byElement,
                                                    Dictionary<long, List<InteractiveTeleport>> byMap,
                                                    Dictionary<(long, int), InteractiveTeleport> byCell,
                                                    Dictionary<(long, int, int), InteractiveTeleport> parCompetence)
        {
            string fichier = Paths.Resolve(ClientGraphFile);
            if (!MapManager.HayMapas || !File.Exists(fichier)) return;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(fichier));
                var lignes = LireLesSupplements(document.RootElement, SensUniqueAllume(), LireLesArriveesDuFichier());
                int poses = 0, ignores = 0;
                foreach (var route in lignes)
                {
                    var erreurs = new List<string>();
                    CheckMaps(route, erreurs);
                    if (erreurs.Count > 0) { ignores++; continue; }
                    if (Poser(route, byElement, byMap, byCell, parCompetence)) poses++;
                    else ignores++;
                }
                Console.WriteLine($"[Téléportation] {poses} passages de plus du graphe du client (D1b-256), {ignores} laissés.");
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
            {
                Console.WriteLine($"[Téléportation] Passages de plus ignorés ({fichier}) : {ex.Message}");
            }
        }

        /// <summary>Pose une ligne là où rien n'est déjà posé ; faux sinon.</summary>
        internal static bool Poser(InteractiveTeleport route,
                                   Dictionary<(long, int), InteractiveTeleport> byElement,
                                   Dictionary<long, List<InteractiveTeleport>> byMap,
                                   Dictionary<(long, int), InteractiveTeleport> byCell,
                                   Dictionary<(long, int, int), InteractiveTeleport> parCompetence)
        {
            if (route.ElementId < 0)   // case au sol sans élément
                return byCell.TryAdd((route.SourceMapId, route.SourceCellId), route);

            if (byElement.ContainsKey((route.SourceMapId, route.ElementId))) return false;
            if (route.ParCompetence)
            {
                if (!parCompetence.TryAdd((route.SourceMapId, route.ElementId, route.SkillId), route)) return false;
                // Une même case peut porter les compétences d'un seul élément : pas d'index par case (le clic choisit).
                if (!byMap.TryGetValue(route.SourceMapId, out var l)) byMap.Add(route.SourceMapId, l = new List<InteractiveTeleport>());
                l.Add(route);
                return true;
            }
            if (byCell.ContainsKey((route.SourceMapId, route.SourceCellId))) return false;
            byElement[(route.SourceMapId, route.ElementId)] = route;
            byCell[(route.SourceMapId, route.SourceCellId)] = route;
            if (!byMap.TryGetValue(route.SourceMapId, out var liste)) byMap.Add(route.SourceMapId, liste = new List<InteractiveTeleport>());
            liste.Add(route);
            return true;
        }

        /// <summary>Étape D1b-233w : les arrivées corrigées de <see cref="FichierArrivees"/> ; vide sans le fichier.</summary>
        internal static IReadOnlyDictionary<CleArrivee, ArriveeCorrigee> LireLesArriveesDuFichier()
        {
            string fichier = Paths.ContentFile(FichierArrivees);
            if (!File.Exists(fichier)) return new Dictionary<CleArrivee, ArriveeCorrigee>();
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(fichier));
                var arrivees = LireLesArrivees(document.RootElement);
                Console.WriteLine($"[Téléportation] {arrivees.Count} arrivées supposées corrigées (D1b-233w).");
                return arrivees;
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
            {
                Console.WriteLine($"[Téléportation] Arrivées corrigées ignorées ({fichier}) : {ex.Message}");
                return new Dictionary<CleArrivee, ArriveeCorrigee>();
            }
        }

        /// <summary>La liste <c>arrivees</c> : une case valide par ligne ; une ligne mal écrite est laissée.</summary>
        internal static Dictionary<CleArrivee, ArriveeCorrigee> LireLesArrivees(JsonElement racine)
        {
            var arrivees = new Dictionary<CleArrivee, ArriveeCorrigee>();
            if (!racine.TryGetProperty("arrivees", out var liste) || liste.ValueKind != JsonValueKind.Array) return arrivees;
            foreach (var a in liste.EnumerateArray())
            {
                int arrivee = a.GetProperty("toCell").GetInt32();
                if (!Astresang.World.Maps.MapGeometry.IsValid(arrivee)) continue;
                var cle = new CleArrivee(a.GetProperty("map").GetInt64(), a.GetProperty("element").GetInt32(),
                                         a.GetProperty("cell").GetInt32(), a.GetProperty("toMap").GetInt64());
                arrivees[cle] = new ArriveeCorrigee(arrivee, a.TryGetProperty("famille", out var f) ? f.GetString() ?? "c" : "c");
            }
            return arrivees;
        }

        /// <summary>La confiance d'une arrivée corrigée, selon sa famille.</summary>
        internal static string ConfianceDe(ArriveeCorrigee a) => a.Famille switch
        {
            "a" => "arrivee-ancienne-donnee",
            "b" => "arrivee-a-cote-du-retour",
            _ => "arrivee-supposee",
        };

        /// <summary>
        /// La liste <c>supplements</c> du catalogue ; les lignes à sens unique seulement si demandé. Une ligne à arrivée
        /// supposée prend la case corrigée de <paramref name="arrivees"/> quand elle y est (D1b-233w).
        /// </summary>
        internal static List<InteractiveTeleport> LireLesSupplements(JsonElement racine, bool sensUnique,
                                                                     IReadOnlyDictionary<CleArrivee, ArriveeCorrigee>? arrivees = null)
        {
            var routes = new List<InteractiveTeleport>();
            if (!racine.TryGetProperty("supplements", out var liste) || liste.ValueKind != JsonValueKind.Array) return routes;
            foreach (var l in liste.EnumerateArray())
            {
                bool aSensUnique = l.TryGetProperty("oneWay", out var o) && o.GetBoolean();
                if (aSensUnique && !sensUnique) continue;
                int source = l.GetProperty("sourceCellId").GetInt32(), arrivee = l.GetProperty("destinationCellId").GetInt32();
                if (!Astresang.World.Maps.MapGeometry.IsValid(source) || !Astresang.World.Maps.MapGeometry.IsValid(arrivee)) continue;
                bool auSol = l.TryGetProperty("byCell", out var b) && b.GetBoolean();
                bool supposee = l.TryGetProperty("assumedLanding", out var s) && s.GetBoolean();
                long carte = l.GetProperty("sourceMapId").GetInt64(), vers = l.GetProperty("destinationMapId").GetInt64();
                int element = auSol ? -1 : l.GetProperty("elementId").GetInt32();
                ArriveeCorrigee corrigee = default;
                bool aCorriger = supposee && arrivees != null &&
                                 arrivees.TryGetValue(new CleArrivee(carte, element, source, vers), out corrigee);
                routes.Add(new InteractiveTeleport
                {
                    SourceMapId = carte,
                    ElementId = element,
                    SourceCellId = source,
                    GfxId = l.GetProperty("gfxId").GetInt32(),
                    InteractiveType = l.GetProperty("interactiveType").GetInt32(),
                    SkillId = auSol ? UseSkill : l.GetProperty("skillId").GetInt32(),
                    DestinationMapId = vers,
                    DestinationCellId = aCorriger ? corrigee.Case : arrivee,
                    SourceVersion = aCorriger ? "graphe D1b-256, arrivée D1b-233w" : "graphe D1b-256",
                    Confidence = aCorriger ? ConfianceDe(corrigee) : supposee ? "arrivee-supposee" : "reverse-element-approx",
                    Criterion = l.TryGetProperty("criterion", out var c) ? c.GetString() ?? "" : "",
                    ParCompetence = l.TryGetProperty("bySkill", out var k) && k.GetBoolean(),
                });
            }
            return routes;
        }
    }
}

namespace Astresang.Server.Managers
{
    /// <summary>Étape D1b-256 : le réglage des passages à sens unique du graphe du client.</summary>
    internal sealed class ReglagesPassages : Reglages.IDeclareReglages
    {
        public const string Module = "Zones";

        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.OuiNon(TeleportManager.ReglageSensUnique, Module,
                "Passages à sens unique du graphe du client (portes, trous, escaliers qui mènent là où aucun zaap ne se " +
                "rejoint à pied ; l'officiel les a). Lu au démarrage du serveur.", false);
        }
    }
}
