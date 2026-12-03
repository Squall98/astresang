using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-82 : les portes que personne ne pouvait atteindre (suite de D1b-52).
    /// </summary>
    /// <remarks>
    /// Sur les 17 portes « injoignables » mesurées par D1b-52, 16 l'étaient seulement pour la mesure
    /// (elle ne comptait pas une arrivée de porte posée sur une case non marchable, que le serveur
    /// ramène à la plus proche). La 17e est un vrai trou des données : la pièce 216664322 (Coraza,
    /// -25,33) avait une porte de sortie (523177) mais aucune d'entrée. Le graphe 2.73 en avait une,
    /// depuis la case 325 de 216663298, écartée parce que son numéro d'élément ne collait pas : elle
    /// est remise à la main dans content/interactives/teleports.json.
    /// Et le bot (portes-1454) a montré que l'arrivée d'une porte était jugée sur la liste rognée
    /// map_walkable_cells.json : TeleportHandler.RouteLanding la juge comme un bord (V151).
    /// </remarks>
    [Collection("MapManager")]
    public class PortesInjoignablesTests
    {
        private const long Couloir = 216663298;
        private const int PorteDEntree = 538073;
        private const long Piece = 216664322;
        private const int CaseDArrivee = 417;

        [Fact]
        public void La_porte_d_entree_de_la_piece_est_ecrite_a_la_main()
        {
            var passages = TeleportContent.Load(Paths.ContentFile(TeleportContent.AuthoredFile));
            var porte = passages.Values.Single(p => p.SourceMapId == Couloir && p.ElementId == PorteDEntree);

            Assert.Equal(325, porte.SourceCell);
            Assert.Equal(55665, porte.GfxId);
            Assert.Equal(114, porte.SkillId);
            Assert.Equal(Piece, porte.DestinationMapId);
            Assert.Equal(CaseDArrivee, porte.DestinationCell);
        }

        [Fact]
        public void La_porte_d_entree_est_un_passage_cliquable()
        {
            Interactives.Initialize();
            TeleportManager.Initialize();
            InteractiveRegistry.Initialize();

            Assert.True(TeleportManager.TryGet(Couloir, PorteDEntree, out var ruta),
                        "la porte 216663298/538073 n'est pas déclarée comme passage");
            Assert.Equal(Piece, ruta.DestinationMapId);
            Assert.Equal(CaseDArrivee, ruta.DestinationCellId);

            Assert.True(InteractiveRegistry.TryResolveUse(
                Couloir, PorteDEntree, Interactives.SkillInstanceOf(PorteDEntree), out var interactif, out var action));
            Assert.Equal(325, interactif.Element.Cell);
            Assert.Equal(InteractiveActionKind.Teleport, action.Kind);
            Assert.Equal(114, action.SkillId);

            // Et la sortie de la pièce, qui existait déjà, ramène bien dans le couloir.
            Assert.True(TeleportManager.TryGet(Piece, 523177, out var sortie));
            Assert.Equal(Couloir, sortie.DestinationMapId);
        }

        // ─── le dédale du Coraza (30,-15) : chaque porte revient par sa jumelle (gauche/gauche, droite/droite) ─

        [Theory]
        [InlineData(115608067, 482736, 491, 115608069, 89)]   // retour de 482738 (case 75, à gauche)
        [InlineData(115608071, 482743, 179, 115608069, 541)]  // retour de 482741 (case 555, à droite)
        [InlineData(115608069, 482739, 109, 115608067, 527)]  // vers 482737 (case 541, à droite)
        [InlineData(115608069, 482740, 546, 115608071, 130)]  // vers 482742 (case 102, à gauche)
        public void Les_portes_jumelles_du_dedale_sont_reappariees(long carte, int element, int caseSource,
                                                                    long versCarte, int versCase)
        {
            var passages = TeleportContent.Load(Paths.ContentFile(TeleportContent.AuthoredFile));
            var porte = passages.Values.Single(p => p.SourceMapId == carte && p.ElementId == element);

            Assert.Equal(caseSource, porte.SourceCell);
            Assert.Equal(versCarte, porte.DestinationMapId);
            Assert.Equal(versCase, porte.DestinationCell);
        }

        // ─── portes-1454 : l'arrivée d'une porte jugée sur la liste complète hors combat ────────

        private const long Salle = 115608069;   // arrivée de la porte 115607045/482722, case 252

        private static void AvecCases(System.Action essai)
        {
            var rp = MapManager.RoleplayCells;
            var walk = MapManager.WalkableCells;
            try
            {
                MapManager.RoleplayCells = new Dictionary<long, HashSet<int>>();
                MapManager.WalkableCells = new Dictionary<long, List<int>>();
                essai();
            }
            finally
            {
                MapManager.RoleplayCells = rp;
                MapManager.WalkableCells = walk;
            }
        }

        [Fact]
        public void Une_arrivee_de_porte_marchable_hors_combat_est_gardee()
        {
            AvecCases(() =>
            {
                // 252 est marchable (liste complète) mais absente de la liste rognée, qui n'a que 214.
                MapManager.RoleplayCells[Salle] = new HashSet<int> { 214, 252, 266 };
                MapManager.WalkableCells[Salle] = new List<int> { 214 };

                Assert.Equal(252, TeleportHandler.RouteLanding(Salle, 252));
            });
        }

        [Fact]
        public void Une_arrivee_de_porte_non_marchable_va_a_la_plus_proche_hors_combat()
        {
            AvecCases(() =>
            {
                MapManager.RoleplayCells[Salle] = new HashSet<int> { 214, 266 };
                MapManager.WalkableCells[Salle] = new List<int> { 214 };

                Assert.Equal(266, TeleportHandler.RouteLanding(Salle, 252));
            });
        }

        [Fact]
        public void Sans_liste_complete_l_arrivee_de_porte_reste_l_ancien_calcul()
        {
            AvecCases(() =>
            {
                MapManager.WalkableCells[Salle] = new List<int> { 214 };

                Assert.Equal(214, TeleportHandler.RouteLanding(Salle, 252));
            });
        }
    }
}
