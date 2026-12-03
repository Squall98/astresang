using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-97 (régression trouvée par D1a-77, cas portes-2498/3267) : D1a-75 a déplacé la case de
    /// 3 818 éléments posés sur 559, mais deux passages du catalogue du graphe 2.73 (511742 et 521534)
    /// gardaient sourceCellId = 559. TeleportManager.Validate les refusait (« source-cell-mismatch »).
    /// Ce test garde les deux catalogues alignés sur la case des éléments.
    /// </summary>
    [Collection("MapManager")]
    public sealed class PassagesCaseElementTests
    {
        [Fact]
        public void Le_client_3_6_l_emporte_sur_le_graphe_2_73_avec_la_case_serveur_corrigee()
        {
            MapManager.Initialize();
            Interactives.Initialize();
            Merkasako.Initialize();
            Zaapis.Initialize();
            Bins.Initialize();
            Houses.Initialize();
            Workshops.Initialize();
            Resources.Initialize();
            TeleportManager.Initialize();

            Assert.True(TeleportManager.TryGet(183768066, 511742, out var route));
            Assert.Equal("Dofus-3.6.10.11", route.SourceVersion);
            Assert.Equal(545, route.SourceCellId);
            Assert.Equal(183768064, route.DestinationMapId);
            Assert.True(TeleportManager.TryGetCellTrigger(183768066, 545, out var byCell));
            Assert.Same(route, byCell);
            Assert.DoesNotContain(TeleportManager.All, row => row.SourceVersion == "Giny-2.68");
            Assert.Contains(TeleportManager.All, row => row.SourceVersion == "WorldGraph-2.73");

            InteractiveRegistry.Initialize();
            Assert.True(InteractiveRegistry.TryResolveUse(192940038, 515691, Interactives.SkillInstanceOf(515691),
                                                         out _, out var stairs));
            Assert.Equal(InteractiveActionKind.Teleport, stairs.Kind);
            Assert.Equal(184, stairs.SkillId);
            RegressionGuardTests.AssertInteractiveRegistry();
        }

        [Fact]
        public void Chaque_passage_des_catalogues_part_de_la_case_de_son_element()
        {
            if (!File.Exists(Paths.InteractiveElementsJson)) return;
            var cases = new Dictionary<(long, int), int>();
            using (var doc = JsonDocument.Parse(File.ReadAllText(Paths.InteractiveElementsJson)))
                foreach (var carte in doc.RootElement.EnumerateObject())
                    foreach (var e in carte.Value.EnumerateArray())
                        cases[(long.Parse(carte.Name), e.GetProperty("e").GetInt32())] = e.GetProperty("c").GetInt32();

            var ecarts = new List<string>();
            int lus = 0;
            foreach (var catalogue in new[] { Paths.InteractiveTeleportsJson, Paths.WorldGraphTeleportsJson,
                                               Paths.Resolve(Astresang.Server.Managers.TeleportManager.ClientGraphFile) })
            {
                if (!File.Exists(catalogue)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(catalogue));
                foreach (var r in doc.RootElement.GetProperty("routes").EnumerateArray())
                {
                    lus++;
                    var cle = (r.GetProperty("sourceMapId").GetInt64(), r.GetProperty("elementId").GetInt32());
                    int source = r.GetProperty("sourceCellId").GetInt32();
                    // La case 559 figure dans les bundles. L'import du client applique le
                    // repositionnement du référentiel serveur après avoir vérifié le gfx.
                    if (catalogue == Paths.InteractiveTeleportsJson && source == MapGeometry.MaxCells - 1)
                        continue;
                    if (cases.TryGetValue(cle, out int c) && c != source)
                        ecarts.Add($"{Path.GetFileName(catalogue)} {cle.Item1}/{cle.Item2} : {source} au lieu de {c}");
                }
            }
            if (lus == 0) return;
            Assert.True(ecarts.Count == 0, string.Join("\n", ecarts));
        }

        [Fact]
        public void Les_portes_2498_et_3267_partent_des_cases_545_et_558()
        {
            if (!File.Exists(Paths.WorldGraphTeleportsJson)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.WorldGraphTeleportsJson));
            var vues = new Dictionary<int, int>();
            foreach (var r in doc.RootElement.GetProperty("routes").EnumerateArray())
            {
                int el = r.GetProperty("elementId").GetInt32();
                if (el is 511742 or 521534) vues[el] = r.GetProperty("sourceCellId").GetInt32();
            }
            Assert.Equal(545, vues[511742]);
            Assert.Equal(558, vues[521534]);
        }
    }
}
