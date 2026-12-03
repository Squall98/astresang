using System.Collections.Generic;
using Astresang.Server;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-52 : les portes que le bot testeur trouvait en KO.
    /// </summary>
    /// <remarks>
    /// Dans la collection MapManager : ces tests remplacent Maps, ScrollActions, RoleplayCells et
    /// WalkableCells, comme MapNeighbourTests, et remettent tout en place à la fin.
    /// </remarks>
    [Collection("MapManager")]
    public class PortesKoTests
    {
        private const long Ici = 138762;      // la carte de portes-0007
        private const long ADroite = 138250;  // sa voisine de droite (son bord gauche y mène)

        private static void AvecCartes(System.Action essai)
        {
            var maps = MapManager.Maps;
            var scrolls = MapManager.ScrollActions;
            var rp = MapManager.RoleplayCells;
            var walk = MapManager.WalkableCells;
            try
            {
                MapManager.Maps = new Dictionary<long, MapInfo>();
                MapManager.ScrollActions = new Dictionary<long, MapScrollAction>();
                MapManager.RoleplayCells = new Dictionary<long, HashSet<int>>();
                MapManager.WalkableCells = new Dictionary<long, List<int>>();
                essai();
            }
            finally
            {
                MapManager.Maps = maps;
                MapManager.ScrollActions = scrolls;
                MapManager.RoleplayCells = rp;
                MapManager.WalkableCells = walk;
            }
        }

        // ─── portes-0482, 0483 (et 1708) : passage depuis une carte qui n'existe pas ─────────────

        [Fact]
        public void Un_passage_depuis_une_carte_inconnue_est_refuse()
        {
            AvecCartes(() =>
            {
                MapManager.Maps[88080666] = new MapInfo { MapId = 88080666 };
                var route = new InteractiveTeleport { SourceMapId = 78905344, ElementId = 462674, DestinationMapId = 88080666 };
                var erreurs = new List<string>();

                TeleportManager.CheckMaps(route, erreurs);

                Assert.Equal(new[] { "missing-source-map" }, erreurs);
            });
        }

        [Fact]
        public void Un_passage_entre_deux_cartes_connues_passe()
        {
            AvecCartes(() =>
            {
                MapManager.Maps[54535199] = new MapInfo { MapId = 54535199 };
                MapManager.Maps[54534175] = new MapInfo { MapId = 54534175 };
                var erreurs = new List<string>();

                TeleportManager.CheckMaps(new InteractiveTeleport { SourceMapId = 54535199, DestinationMapId = 54534175 }, erreurs);

                Assert.Empty(erreurs);
            });
        }

        [Fact]
        public void L_arrivee_inconnue_reste_refusee()
        {
            AvecCartes(() =>
            {
                MapManager.Maps[78905350] = new MapInfo { MapId = 78905350 };
                var erreurs = new List<string>();

                TeleportManager.CheckMaps(new InteractiveTeleport { SourceMapId = 78905350, DestinationMapId = 78905344 }, erreurs);

                Assert.Equal(new[] { "missing-destination-map" }, erreurs);
            });
        }

        // ─── portes-0007 : arriver par un bord sur une case marchable hors combat ────────────────

        [Fact]
        public void Case_d_en_face_marchable_hors_combat_gardee_meme_si_bloquee_en_combat()
        {
            // La carte de portes-0007 : la porte (case 138) est dans une petite partie de 7 cases
            // collée au bord droit. En venant de 138250 (case 182), la case d'en face est 195 :
            // marchable hors combat, pas en combat. Avant, elle devenait 193 (liste rognée), dans
            // une autre partie de la carte, et la porte n'était joignable par aucun chemin.
            AvecCartes(() =>
            {
                MapManager.RoleplayCells[Ici] = new HashSet<int> { 138, 152, 153, 166, 167, 181, 195, 193 };
                MapManager.WalkableCells[Ici] = new List<int> { 193 };

                Assert.Equal(195, MapManager.LandingCell(Ici, 195));
            });
        }

        [Fact]
        public void Case_d_en_face_bloquee_la_plus_proche_hors_combat()
        {
            AvecCartes(() =>
            {
                MapManager.RoleplayCells[ADroite] = new HashSet<int> { 155, 400 };   // 140 bloquée
                MapManager.WalkableCells[ADroite] = new List<int> { 400 };

                Assert.Equal(155, MapManager.LandingCell(ADroite, 140));
            });
        }

        [Fact]
        public void Carte_sans_liste_complete_rend_moins_un()
        {
            // L'appelant (WorldMoveHandler.Landing) garde alors son ancien calcul.
            AvecCartes(() => Assert.Equal(-1, MapManager.LandingCell(Ici, 195)));
        }
    }
}
