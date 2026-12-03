using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-233w : les 204 lignes « supplements » du graphe du client à arrivée supposée (D1b-256). 105 posaient le
    /// joueur dans une partie de la carte d'arrivée sans aucune sortie (ni porte, ni passage au sol, ni case de
    /// changement de carte du client). 69 prennent une case corrigée de <c>content/interactives/arrivees-supposees.json</c>
    /// (b : à côté du passage de retour, 68 dans le dédale à sens unique ; c : supposée, la case libre la plus proche
    /// du centre de la partie qui a la sortie, 1). Les 36 autres vont sur des cartes sans aucune sortie : laissées.
    /// Mesure : <c>developpement\D1b-233-etapes-bloquees\essais\arrivees\mesurer.py</c>.
    /// </summary>
    [Collection("MapManager")]
    public sealed class ArriveesSansRetourTests
    {
        private static void Charger()
        {
            if (MapManager.GetMapInfo(138760) == null) MapManager.Initialize();
            Interactives.Initialize();
            TeleportManager.Initialize();
        }

        private static JsonDocument Graphe() => JsonDocument.Parse(File.ReadAllText(Paths.Resolve(TeleportManager.ClientGraphFile)));

        /// <summary>Toutes les lignes, sens unique compris, avec les arrivées corrigées du fichier.</summary>
        private static List<InteractiveTeleport> Supplements()
        {
            using var g = Graphe();
            return TeleportManager.LireLesSupplements(g.RootElement, sensUnique: true, TeleportManager.LireLesArriveesDuFichier());
        }

        /// <summary>Les cases marchables hors combat que l'on rejoint à pied depuis une case (huit voisines).</summary>
        private static HashSet<int> Partie(long carte, int depart)
        {
            var vues = new HashSet<int>();
            if (!ControleMarche.Marchable(carte, depart)) return vues;
            vues.Add(depart);
            var file = new Queue<int>(vues);
            while (file.Count > 0)
                foreach (int v in Voisines(file.Dequeue()))
                    if (ControleMarche.Marchable(carte, v) && vues.Add(v)) file.Enqueue(v);
            return vues;
        }

        private static IEnumerable<int> Voisines(int cell)
        {
            var (x, y) = MapGeometry.CellToPoint(cell);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    int v = MapGeometry.PointToCell(x + dx, y + dy);
                    if (v >= 0 && v != cell) yield return v;
                }
        }

        /// <summary>Une case d'élément ou de passage sert depuis la partie qui la contient ou la touche.</summary>
        private static bool Touche(HashSet<int> partie, int cell) => partie.Contains(cell) || Voisines(cell).Any(partie.Contains);

        // ─── les sorties d'une partie ──────────────────────────────────────────────────────────────────────────
        private sealed class Sorties
        {
            private readonly Dictionary<long, List<InteractiveTeleport>> _parCarte = new();
            private readonly Dictionary<long, Dictionary<int, int>> _bords = new();
            private readonly Dictionary<long, long[]> _voisines = new();
            private readonly HashSet<(long, int)> _exceptions = new();

            public Sorties(IEnumerable<InteractiveTeleport> supplements)
            {
                foreach (var r in TeleportManager.All.Concat(TeleportManager.ParCompetence).Concat(supplements))
                {
                    if (!_parCarte.TryGetValue(r.SourceMapId, out var l)) _parCarte[r.SourceMapId] = l = new List<InteractiveTeleport>();
                    l.Add(r);
                }
                string fixture = Path.Combine(AppContext.BaseDirectory, "World", "Donnees", "bords-client-arrivees-supposees.json");
                using (var doc = JsonDocument.Parse(File.ReadAllText(fixture)))
                    foreach (var carte in doc.RootElement.GetProperty("cartes").EnumerateObject())
                        _bords[long.Parse(carte.Name)] = carte.Value.EnumerateObject().ToDictionary(c => int.Parse(c.Name), c => c.Value.GetInt32());
                using (var doc = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("map_neighbours.json"))))
                    foreach (var carte in doc.RootElement.EnumerateObject())
                        if (long.TryParse(carte.Name, out long id))
                            _voisines[id] = new[] { "right", "bottom", "left", "top" }
                                .Select(k => carte.Value.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0).ToArray();
                using (var doc = JsonDocument.Parse(File.ReadAllText(Paths.Resolve(BordsDeCarte.FichierExceptions))))
                    foreach (var x in doc.RootElement.GetProperty("exceptions").EnumerateArray())
                        _exceptions.Add((x.GetProperty("map").GetInt64(), Array.IndexOf(new[] { "right", "bottom", "left", "top" }, x.GetProperty("side").GetString())));
            }

            // mapChangeData du client : droite 1|2|128, bas 2|4|8, gauche 8|16|32, haut 32|64|128 (ordre de map_neighbours).
            private static readonly int[] Bits = { 1 | 2 | 128, 2 | 4 | 8, 8 | 16 | 32, 32 | 64 | 128 };

            private bool BordVersUneVoisine(long carte, int cell, int mcd)
            {
                var scroll = MapManager.GetScrollAction(carte);
                long[] parScroll = scroll == null ? new long[4] : new[] { scroll.RightMapId, scroll.BottomMapId, scroll.LeftMapId, scroll.TopMapId };
                _voisines.TryGetValue(carte, out var duClient);
                for (int cote = 0; cote < 4; cote++)
                {
                    if ((mcd & Bits[cote]) == 0) continue;
                    if ((duClient != null && duClient[cote] > 0 && duClient[cote] != carte) || parScroll[cote] > 0 ||
                        _exceptions.Contains((carte, cote)))
                        return true;
                }
                return false;
            }

            /// <summary>La partie a-t-elle une porte, un passage au sol ou une case de changement de carte du client ?</summary>
            public bool Aucune(long carte, HashSet<int> partie, out string laquelle)
            {
                laquelle = "";
                foreach (var r in _parCarte.GetValueOrDefault(carte) ?? new List<InteractiveTeleport>())
                    if (r.DestinationMapId != carte && Touche(partie, r.SourceCellId))
                    {
                        laquelle = $"passage {r.ElementId} case {r.SourceCellId} vers {r.DestinationMapId}";
                        return false;
                    }
                for (int c = 0; c < MapGeometry.MaxCells; c++)
                    if (TeleportManager.TryGetCellTrigger(carte, c, out var sol) && sol.DestinationMapId != carte && Touche(partie, c))
                    {
                        laquelle = $"passage au sol case {c} vers {sol.DestinationMapId}";
                        return false;
                    }
                foreach (var (c, mcd) in _bords.GetValueOrDefault(carte) ?? new Dictionary<int, int>())
                    if (partie.Contains(c) && BordVersUneVoisine(carte, c, mcd))
                    {
                        laquelle = $"bord case {c}";
                        return false;
                    }
                return true;
            }

            public bool CarteSansSortie(long carte)
            {
                var vues = new HashSet<int>();
                for (int c = 0; c < MapGeometry.MaxCells; c++)
                {
                    if (vues.Contains(c) || !ControleMarche.Marchable(carte, c)) continue;
                    var p = Partie(carte, c);
                    vues.UnionWith(p);
                    if (!Aucune(carte, p, out _)) return false;
                }
                return true;
            }
        }

        // ─── la lecture ─────────────────────────────────────────────────────────────────────────────────────────
        [Fact]
        public void Seule_une_arrivee_supposee_prend_la_case_corrigee_et_sa_famille()
        {
            const string catalogue = @"{ ""supplements"": [
  {""sourceMapId"":1,""elementId"":10,""sourceCellId"":100,""gfxId"":5,""interactiveType"":-1,""skillId"":184,""destinationMapId"":2,""destinationCellId"":280,""criterion"":"""",""byCell"":false,""assumedLanding"":true,""bySkill"":false,""oneWay"":false},
  {""sourceMapId"":1,""elementId"":-1,""sourceCellId"":300,""gfxId"":0,""interactiveType"":0,""skillId"":0,""destinationMapId"":3,""destinationCellId"":280,""criterion"":"""",""byCell"":true,""assumedLanding"":true,""bySkill"":false,""oneWay"":true},
  {""sourceMapId"":1,""elementId"":11,""sourceCellId"":301,""gfxId"":5,""interactiveType"":-1,""skillId"":184,""destinationMapId"":4,""destinationCellId"":202,""criterion"":"""",""byCell"":false,""assumedLanding"":false,""bySkill"":false,""oneWay"":false},
  {""sourceMapId"":1,""elementId"":12,""sourceCellId"":302,""gfxId"":5,""interactiveType"":-1,""skillId"":184,""destinationMapId"":5,""destinationCellId"":280,""criterion"":"""",""byCell"":false,""assumedLanding"":true,""bySkill"":false,""oneWay"":false}
] }";
            const string fichier = @"{ ""arrivees"": [
  {""map"":1,""element"":10,""cell"":100,""toMap"":2,""toCell"":133,""famille"":""a""},
  {""map"":1,""element"":-1,""cell"":300,""toMap"":3,""toCell"":134,""famille"":""b""},
  {""map"":1,""element"":11,""cell"":301,""toMap"":4,""toCell"":135,""famille"":""b""},
  {""map"":1,""element"":12,""cell"":302,""toMap"":5,""toCell"":999,""famille"":""c""}
] }";
            using var c = JsonDocument.Parse(catalogue);
            using var f = JsonDocument.Parse(fichier);
            var arrivees = TeleportManager.LireLesArrivees(f.RootElement);
            Assert.Equal(3, arrivees.Count);   // la case 999 n'existe pas : ligne laissée

            var lignes = TeleportManager.LireLesSupplements(c.RootElement, sensUnique: true, arrivees);
            var a = lignes.Single(r => r.DestinationMapId == 2);
            Assert.Equal(133, a.DestinationCellId);
            Assert.Equal("arrivee-ancienne-donnee", a.Confidence);
            var sol = lignes.Single(r => r.DestinationMapId == 3);
            Assert.Equal(134, sol.DestinationCellId);
            Assert.Equal("arrivee-a-cote-du-retour", sol.Confidence);
            var connue = lignes.Single(r => r.DestinationMapId == 4);   // arrivée du graphe, pas supposée : gardée
            Assert.Equal(202, connue.DestinationCellId);
            var laissee = lignes.Single(r => r.DestinationMapId == 5);
            Assert.Equal(280, laissee.DestinationCellId);
            Assert.Equal("arrivee-supposee", laissee.Confidence);

            // Sans fichier : comme avant D1b-233w.
            Assert.Equal(280, TeleportManager.LireLesSupplements(c.RootElement, sensUnique: true).Single(r => r.DestinationMapId == 2).DestinationCellId);
        }

        // ─── famille b : à côté du passage de retour (dédale, sens unique) ──────────────────────────────────────
        [Fact]
        public void Famille_b_le_dedale_pose_a_cote_de_la_porte_qui_ramene()
        {
            Charger();
            const long Salle = 34340864, Voisine = 34341122;
            var aller = Supplements().Single(r => r.SourceMapId == Salle && r.ElementId == 503930);
            Assert.Equal(Voisine, aller.DestinationMapId);
            Assert.Equal(496, aller.DestinationCellId);
            Assert.Equal("arrivee-a-cote-du-retour", aller.Confidence);

            int posee = TeleportHandler.RouteLanding(Voisine, aller.DestinationCellId);
            Assert.Equal(496, posee);
            var retour = Supplements().Single(r => r.SourceMapId == Voisine && r.ElementId == 503816);
            Assert.Equal(Salle, retour.DestinationMapId);
            Assert.True(Touche(Partie(Voisine, posee), retour.SourceCellId), "la porte du retour n'est pas à portée de l'arrivée");

            // L'ancienne arrivée supposée (centre, 282) : la grande partie du milieu, d'où aucune porte ne se touche.
            var milieu = Partie(Voisine, TeleportHandler.RouteLanding(Voisine, 282));
            Assert.DoesNotContain(posee, milieu);
            Assert.False(Touche(milieu, retour.SourceCellId));
        }

        // ─── famille c : supposée, dans la partie qui a la sortie ───────────────────────────────────────────────
        [Fact]
        public void Famille_c_la_porte_165412864_pose_dans_la_partie_de_la_porte_de_sortie()
        {
            Charger();
            const long Depart = 165412864, Arrivee = 165413888;
            Assert.True(TeleportManager.TryGet(Depart, 508991, out var route), "la porte 165412864/508991 n'est pas un passage");
            Assert.Equal(Arrivee, route.DestinationMapId);
            Assert.Equal(368, route.DestinationCellId);
            Assert.Equal("arrivee-supposee", route.Confidence);
            Assert.Equal("PO>17751,0", route.Criterion);   // la condition du client reste

            int posee = TeleportHandler.RouteLanding(Arrivee, route.DestinationCellId);
            Assert.Equal(368, posee);
            Assert.True(TeleportManager.TryGet(Arrivee, 508992, out var sortie));
            Assert.Equal(122161667, sortie.DestinationMapId);
            Assert.True(Touche(Partie(Arrivee, posee), sortie.SourceCellId));

            // Avant : la case 266, une poche de six cases sans porte ni bord.
            var poche = Partie(Arrivee, TeleportHandler.RouteLanding(Arrivee, 266));
            Assert.Equal(6, poche.Count);
            Assert.False(Touche(poche, sortie.SourceCellId));
        }

        // ─── les 204 lignes ─────────────────────────────────────────────────────────────────────────────────────
        /// <summary>Les lignes à arrivée supposée qui posent dans une partie sans sortie (hors cartes sans sortie du tout).</summary>
        private static (int Supposees, int SansIssue, List<string> Fautes) Juger(
            JsonElement graphe, IReadOnlyDictionary<TeleportManager.CleArrivee, TeleportManager.ArriveeCorrigee> corrigees,
            Sorties sorties, HashSet<(long, int, long)> laissees)
        {
            int supposees = 0, sansIssue = 0;
            var fautes = new List<string>();
            foreach (var l in graphe.GetProperty("supplements").EnumerateArray())
            {
                if (!l.GetProperty("assumedLanding").GetBoolean()) continue;
                supposees++;
                long de = l.GetProperty("sourceMapId").GetInt64(), vers = l.GetProperty("destinationMapId").GetInt64();
                bool auSol = l.GetProperty("byCell").GetBoolean();
                int element = auSol ? -1 : l.GetProperty("elementId").GetInt32(), source = l.GetProperty("sourceCellId").GetInt32();
                int caseVoulue = corrigees.TryGetValue(new TeleportManager.CleArrivee(de, element, source, vers), out var c)
                    ? c.Case : l.GetProperty("destinationCellId").GetInt32();
                // Un passage écrit à la main (D1b-233t) passe avant la ligne supplements.
                if (!auSol && TeleportManager.TryGet(de, element, out var pose) && pose.Confidence == "authored" && pose.DestinationMapId == vers)
                    caseVoulue = pose.DestinationCellId;

                int posee = TeleportHandler.RouteLanding(vers, caseVoulue);
                var partie = Partie(vers, posee);
                if (partie.Count > 0 && !sorties.Aucune(vers, partie, out _)) continue;
                if (laissees.Contains((de, element, vers)) && sorties.CarteSansSortie(vers)) { sansIssue++; continue; }
                fautes.Add($"{de}/{element} (case {source}) -> {vers} case {posee} : partie de {partie.Count} cases sans sortie");
            }
            return (supposees, sansIssue, fautes);
        }

        [Fact]
        public void Aucune_arrivee_supposee_ne_pose_dans_une_partie_sans_sortie()
        {
            Charger();
            using var g = Graphe();
            var corrigees = TeleportManager.LireLesArriveesDuFichier();
            var sorties = new Sorties(TeleportManager.LireLesSupplements(g.RootElement, sensUnique: true, corrigees));

            using var fichier = JsonDocument.Parse(File.ReadAllText(Paths.ContentFile(TeleportManager.FichierArrivees)));
            var laissees = fichier.RootElement.GetProperty("sansSortie").EnumerateArray()
                .Select(x => (x.GetProperty("map").GetInt64(), x.GetProperty("element").GetInt32(), x.GetProperty("toMap").GetInt64()))
                .ToHashSet();
            Assert.Equal(69, corrigees.Count);
            Assert.Equal(36, laissees.Count);

            var (supposees, sansIssue, fautes) = Juger(g.RootElement, corrigees, sorties, laissees);
            Assert.Equal(204, supposees);
            Assert.True(fautes.Count == 0, $"{fautes.Count} arrivées sans sortie : " + string.Join(" ; ", fautes));
            Assert.True(sansIssue <= laissees.Count, $"{sansIssue} lignes vers une carte sans sortie");

            // Sans le fichier (avant D1b-233w), les 69 lignes corrigées posaient dans une partie sans sortie.
            var avant = Juger(g.RootElement, new Dictionary<TeleportManager.CleArrivee, TeleportManager.ArriveeCorrigee>(), sorties, laissees);
            Assert.Equal(corrigees.Count, avant.Fautes.Count);
        }
    }
}
