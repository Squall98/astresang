using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-217 (suggestion S2) : la grande porte de la Route des âmes, élément 489331 de la carte
    /// 154010882 (case 186), mène à l'intérieur 153355270 (case 401). Elle était en base mais jamais cliquable.
    /// </summary>
    [Collection("MapManager")]
    public sealed class PorteRouteDesAmesTests
    {
        private readonly ITestOutputHelper _sortie;
        public PorteRouteDesAmesTests(ITestOutputHelper sortie) => _sortie = sortie;

        private const long Route = 154010882;
        private const int Porte = 489331;

        private static void Monter()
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
            InteractiveRegistry.Initialize();
        }

        [Fact]
        public void La_porte_est_un_passage_declare_sur_sa_carte()
        {
            Monter();
            Assert.True(TeleportManager.TryGet(Route, Porte, out var route), "le passage 489331 n'est pas actif");
            _sortie.WriteLine($"route {route.SourceVersion} case {route.SourceCellId} -> {route.DestinationMapId}/{route.DestinationCellId} skill {route.SkillId} type {route.InteractiveType}");
            Assert.Equal(153355270, route.DestinationMapId);

            var surLaCarte = InteractiveRegistry.OnMap(Route).Where(i => i.Element.Id == Porte).ToList();
            foreach (var i in surLaCarte)
                _sortie.WriteLine($"registre : case {i.Element.Cell} gfx {i.Element.Gfx} type {i.Type} actions " +
                                  string.Join(",", i.Actions.Select(a => $"{a.Kind}/{a.SkillId}/{a.SkillInstanceId}")));
            var porte = Assert.Single(surLaCarte);
            Assert.Contains(porte.Actions, a => a.Kind == InteractiveActionKind.Teleport);
        }
    }
}
