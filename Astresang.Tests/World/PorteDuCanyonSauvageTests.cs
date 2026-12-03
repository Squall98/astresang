using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Astresang.World.Content;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-233t (bot, recolte-00204 « clic sans effet ») : la carte 138760 (Canyon sauvage, -15,8) a deux
    /// parties. La grande (238 cases) a la porte 437329 qui ramène à 37227523 ; la petite du haut (54 cases) a la
    /// ressource 437159 (case 189) et la case de sortie 62 vers 37227523. La porte 437330 (37227523, case 99) n'avait
    /// qu'une ligne « supplements » du graphe du client, à l'arrivée supposée au centre (281, la grande partie) : la
    /// petite partie n'avait plus aucune entrée, et le bot, posé sur 281, récoltait de 6 cases (refus « [Triche]
    /// Récolte »). L'arrivée est remise à la main sur 133, celle de la ligne Giny 2.68 de cet élément.
    /// </summary>
    [Collection("MapManager")]
    public class PorteDuCanyonSauvageTests
    {
        private const long Canyon = 37227523;
        private const int Porte = 437330;
        private const long Corniche = 138760;
        private const int Arrivee = 133;
        private const int CaseRessource = 189;   // ressource 437159
        private const int CaseDeSortie = 62;     // case de passage vers 37227523
        private const int CentreSuppose = 281;   // l'arrivée supposée de la ligne supplements

        private static void Charger()
        {
            if (MapManager.GetMapInfo(Corniche) == null) MapManager.Initialize();
            Interactives.Initialize();
            TeleportManager.Initialize();
        }

        /// <summary>Les cases marchables hors combat que l'on rejoint à pied depuis une case (huit voisines).</summary>
        private static HashSet<int> Partie(long carte, int depart)
        {
            var vues = new HashSet<int> { depart };
            var file = new Queue<int>(vues);
            while (file.Count > 0)
            {
                var (x, y) = MapGeometry.CellToPoint(file.Dequeue());
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int v = MapGeometry.PointToCell(x + dx, y + dy);
                        if (v >= 0 && ControleMarche.Marchable(carte, v) && vues.Add(v)) file.Enqueue(v);
                    }
            }
            return vues;
        }

        [Fact]
        public void La_porte_est_ecrite_a_la_main_vers_la_petite_partie()
        {
            var passages = TeleportContent.Load(Paths.ContentFile(TeleportContent.AuthoredFile));
            var porte = passages.Values.Single(p => p.SourceMapId == Canyon && p.ElementId == Porte);

            Assert.Equal(99, porte.SourceCell);
            Assert.Equal(184, porte.SkillId);
            Assert.Equal(Corniche, porte.DestinationMapId);
            Assert.Equal(Arrivee, porte.DestinationCell);
        }

        [Fact]
        public void La_porte_pose_dans_la_partie_de_la_ressource_et_de_sa_sortie()
        {
            Charger();
            Assert.True(TeleportManager.TryGet(Canyon, Porte, out var route), "la porte 37227523/437330 n'est pas un passage");
            Assert.Equal(Corniche, route.DestinationMapId);

            int posee = TeleportHandler.RouteLanding(route.DestinationMapId, route.DestinationCellId);
            Assert.Equal(Arrivee, posee);
            Assert.False(TeleportManager.TryGetCellTrigger(Corniche, posee, out _), "l'arrivée est une case de passage");

            var partie = Partie(Corniche, posee);
            Assert.DoesNotContain(CentreSuppose, partie);   // deux parties : l'ancienne arrivée était de l'autre côté
            Assert.Contains(CaseDeSortie, partie);
            Assert.True(TeleportManager.TryGetCellTrigger(Corniche, CaseDeSortie, out var sortie));
            Assert.Equal(Canyon, sortie.DestinationMapId);

            // Et la ressource se récolte depuis cette partie, au sens du contrôle de récolte.
            Assert.Contains(partie, c => ControleInteractifs.APortee(
                c, CaseRessource, v => ControleMarche.Marchable(Corniche, v)).Accepte);
        }

        [Fact]
        public void Depuis_l_ancienne_arrivee_supposee_la_ressource_ne_se_recoltait_pas()
        {
            Charger();
            var grande = Partie(Corniche, CentreSuppose);
            Assert.DoesNotContain(grande, c => ControleInteractifs.APortee(
                c, CaseRessource, v => ControleMarche.Marchable(Corniche, v)).Accepte);
        }
    }
}
