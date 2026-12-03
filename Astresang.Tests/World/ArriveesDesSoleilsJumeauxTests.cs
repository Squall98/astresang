using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Relecture D1b-184 (point 6) des soleils jumeaux de D1b-165 : un soleil écrit dans
    /// content/interactives/teleports.json est une case de passage (fin de marche dessus = départ vers
    /// la carte d'avant). Aucune arrivée ne doit tomber dessus : avant, 101715471/505451 et 505450
    /// posaient le joueur sur 101715473:157 (le soleil 505437), 101715475/505445 et 505444 sur
    /// 101715477:170 (505390), et deux autres routes sur 505114 et 505643.
    /// </summary>
    [Collection("MapManager")]
    public class ArriveesDesSoleilsJumeauxTests
    {
        /// <summary>Le soleil de sortie (gfx 3507, compétence 339), comme l'écrit D1b-165.</summary>
        private const int GfxSoleil = 3507;
        private const int CompetenceSoleil = 339;

        [Fact]
        public void Aucune_arrivee_ne_tombe_sur_un_soleil_ecrit()
        {
            Interactives.Initialize();
            TeleportManager.Initialize();
            var soleils = TeleportContent.Load(Paths.ContentFile(TeleportContent.AuthoredFile)).Values
                .Where(p => p.GfxId == GfxSoleil && p.SkillId == CompetenceSoleil)
                .Select(p => (p.SourceMapId, p.SourceCell))
                .ToHashSet();
            Assert.NotEmpty(soleils);

            var surUnSoleil = TeleportManager.All
                .Where(r => soleils.Contains((r.DestinationMapId, r.DestinationCellId)))
                .Select(r => $"{r.SourceMapId}/{r.ElementId} -> {r.DestinationMapId}:{r.DestinationCellId}")
                .OrderBy(s => s)
                .ToList();
            Assert.Empty(surUnSoleil);
        }

        [Theory]
        [InlineData(101715471, 505450, 101715473, 185)]
        [InlineData(101715471, 505451, 101715473, 185)]
        [InlineData(101715475, 505444, 101715477, 198)]
        [InlineData(101715475, 505445, 101715477, 198)]
        public void Les_deux_seuils_de_retour_posent_sur_une_case_sure(long carte, int element, long versCarte, int versCase)
        {
            Interactives.Initialize();
            TeleportManager.Initialize();
            Assert.True(TeleportManager.TryGet(carte, element, out var route));
            Assert.Equal(versCarte, route.DestinationMapId);
            Assert.Equal(versCase, route.DestinationCellId);
            Assert.False(TeleportManager.TryGetCellTrigger(versCarte, versCase, out _), "l'arrivée est une case de passage");
        }
    }
}
