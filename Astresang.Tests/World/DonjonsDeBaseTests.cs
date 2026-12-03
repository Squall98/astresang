using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.World
{
    [Collection("Réglages du serveur")]
    public sealed class DonjonsDeBaseTests
    {
        // Ces accès ont un parcours à mécanique dans le jeu. Le catalogue de cette copie
        // ne contient pas les fiches de parcours nécessaires pour vérifier leur accès complet.
        private static readonly Dictionary<int, string> AccesParticuliers = new()
        {
            [4] = "Centre du labyrinthe : dalles et reliques avant l'accès au Minotoror.",
            [13] = "Donjon des Bworks : le placement existant de Bowork et la carte d'entrée brute diffèrent.",
            [31] = "Kralamoure : ouverture par les salles aux dalles.",
            [33] = "Donjon des Larves : entrée et progression par les mécanismes des salles.",
        };

        private static DungeonManager.Dungeon[] DonjonsDeBase()
        {
            if (!DungeonManager.IsLoaded) DungeonManager.Initialize();
            var donjons = DungeonManager.All.Values
                .Where(d => !d.Name.StartsWith("Expedici", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.Equal(127, donjons.Length);
            return donjons;
        }

        [Fact]
        public void Les_entrees_ont_un_gardien_ou_un_acces_particulier_documente()
        {
            var donjons = DonjonsDeBase();
            Npcs.Initialize();
            DungeonDoor.Initialize();
            // UsageObjetsTests remplace la table statique par un fichier d'essai : relire la vraie.
            DonneesUsage.Charger(Paths.Resolve("objets_usage.json"));

            using var fichier = JsonDocument.Parse(File.ReadAllText(Paths.Resolve(DungeonEntrances.Fichier)));
            using var cartes = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("map_marche_cells.json")));
            using var elements = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("interactive_elements.json")));
            var fiches = fichier.RootElement.GetProperty("donjons");
            var absents = new List<int>();
            var positionsSupposees = 0;

            foreach (var d in donjons)
            {
                var poses = Npcs.Of(d.EntranceMapId);
                var cle = d.Id.ToString();
                int gardien = DungeonEntrances.GardienDe(d);
                if (fiches.TryGetProperty(cle, out var fiche) && fiche.TryGetProperty("entree_par_objet", out var objet))
                {
                    int reference = objet.GetProperty("reference").GetInt32();
                    long carte = objet.GetProperty("carte").GetInt64();
                    int cellule = objet.GetProperty("case").GetInt32();
                    Assert.Contains(d.Required, r => r.Item == objet.GetProperty("objet").GetInt32());
                    Assert.Contains(carte, d.Rooms);
                    Assert.Equal((carte, cellule), DonneesUsage.Reference(reference));
                }
                else if (gardien != 0)
                {
                    var pose = Assert.Single(poses, p => p.NpcId == gardien);
                    var placement = fiche.GetProperty("gardien");

                    var options = DungeonEntrances.RepliquesDe(d, gardien);
                    var modele = Assert.IsType<Npcs.Template>(Npcs.TemplateOf(gardien));
                    foreach (long reponse in new[] { options.Key, options.Keyring, options.Resume }.Where(r => r != 0))
                        Assert.Contains(reponse, modele.Replies);
                    if (placement.TryGetProperty("repliques", out _) || placement.TryGetProperty("case_supposee", out _))
                    {
                        Assert.True(options.Key != 0 || d.Required.Count == 0, $"Donjon {d.Id}, clef");
                        Assert.True(options.Keyring != 0 || !d.OnKeyring, $"Donjon {d.Id}, trousseau");
                    }

                    if (!placement.TryGetProperty("case_supposee", out var supposee) || !supposee.GetBoolean())
                        continue;

                    positionsSupposees++;
                    Assert.Equal(d.EntranceMapId, placement.GetProperty("carte").GetInt64());
                    Assert.Equal(pose.Cell, placement.GetProperty("case").GetInt32());
                    var marche = MapManager.DecodificarCasillas(cartes.RootElement.GetProperty(d.EntranceMapId.ToString()).GetString()!);
                    Assert.Contains(pose.Cell, marche);
                    Assert.True(MapGeometry.GetNeighbors(pose.Cell).Count(marche.Contains) >= 2, $"Donjon {d.Id}");
                    Assert.DoesNotContain(poses, p => p.NpcId != gardien && p.Cell == pose.Cell);
                    if (elements.RootElement.TryGetProperty(d.EntranceMapId.ToString(), out var interactifs))
                        Assert.DoesNotContain(interactifs.EnumerateArray(), e => e.GetProperty("c").GetInt32() == pose.Cell);

                }
                else if (!AccesParticuliers.ContainsKey(d.Id)
                         && !poses.Any(p => DungeonDoor.For(p.NpcId).Key != 0 || DungeonDoor.For(p.NpcId).Keyring != 0))
                {
                    absents.Add(d.Id);
                }
            }

            Assert.Equal(39, positionsSupposees); // D1b-236 : + Kazy Ingalsse (Tofulailler Royal, 50)
            Assert.Empty(absents);
        }

        [Theory]
        // D1b-236 : deux donjons sur la même carte d'entrée ; la réplique choisie dit lequel.
        [InlineData(166985728L, 1034, 4531L, 11)]
        [InlineData(166985728L, 1034, 8854L, 11)]
        [InlineData(166985728L, 1034, 4544L, 49)]
        [InlineData(166985728L, 1034, 8856L, 49)]
        [InlineData(96338944L, 777, 2797L, 48)]
        [InlineData(96338944L, 778, 2798L, 50)]
        [InlineData(96338944L, 778, 13403L, 50)]
        public void Une_carte_d_entree_partagee_ouvre_le_donjon_de_la_reponse(long carte, int pnj, long reponse, int attendu)
        {
            DonjonsDeBase();
            Assert.Equal(attendu, DungeonHandler.DonjonDeLaReponse(carte, pnj, reponse)?.Id);
            Assert.Contains(DungeonManager.AllAtEntrance(carte), d => d.Id == attendu);
        }

        [Fact]
        public void Kazy_Ingalsse_garde_seul_le_Tofulailler_Royal()
        {
            DonjonsDeBase();
            Assert.Equal(new[] { 50 }, DungeonHandler.DonjonsDuGardien(96338944L, 778).Select(d => d.Id));
            Assert.Equal(new[] { 48 }, DungeonHandler.DonjonsDuGardien(96338944L, 777).Select(d => d.Id));
            Assert.Equal(new[] { 11, 49 }, DungeonHandler.DonjonsDuGardien(166985728L, 1034).Select(d => d.Id));
        }

        [Fact]
        public void Les_boss_de_base_composes_sont_dans_la_derniere_salle()
        {
            var donjons = DonjonsDeBase();
            MobSpawnManager.InitializeAndSpawnAll();
            var erreurs = new List<string>();
            foreach (var d in donjons)
            {
                foreach (int boss in d.Bosses)
                {
                    var cartes = d.Rooms.Where(c => MobSpawnManager.GetMobsForMap(c)
                        .Any(g => g.Members.Any(m => m.Monster?.Id == boss))).ToArray();
                    if (!cartes.SequenceEqual(new[] { d.LastRoom }))
                        erreurs.Add($"{d.Id}, boss {boss}, dernière {d.LastRoom}, présence [{string.Join(", ", cartes)}]");
                }
            }
            Assert.True(erreurs.Count == 0, string.Join(Environment.NewLine, erreurs));
        }

        [Fact]
        public void Les_objectifs_du_client_confirment_la_derniere_salle_corrigee()
        {
            var donjons = DonjonsDeBase().ToDictionary(d => d.Id);
            using var fichier = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("quests_3.6.10.10.json")));
            var objectifs = fichier.RootElement.GetProperty("objectives");
            var sources = new Dictionary<int, int>
            {
                [3] = 11394, [4] = 8663, [6] = 9947, [15] = 9923, [18] = 9709, [19] = 5524, [21] = 1595,
                [30] = 9932, [45] = 5368, [47] = 578, [50] = 616, [52] = 5279, [57] = 10053, [58] = 4143,
                [67] = 7166, [72] = 7921, [83] = 9024, [96] = 10839, [105] = 12671, [107] = 12997,
            };
            foreach (var (donjon, source) in sources)
            {
                var d = donjons[donjon];
                var objectif = objectifs.GetProperty(source.ToString());
                Assert.Contains(objectif.GetProperty("params")[0].GetInt32(), d.Bosses);
                Assert.Equal(objectif.GetProperty("map").GetInt64(), d.LastRoom);
            }
        }
    }
}
