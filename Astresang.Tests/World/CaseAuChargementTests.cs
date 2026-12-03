using System.Collections.Generic;
using Astresang.Server;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-199 (parcours D1b-193) : entré par le bord bas sur 153881601, case 22, le joueur était déplacé à la 92
    /// en revenant : le contrôle du chargement ne lisait que la liste rognée des bords (WalkableCells). Il juge
    /// maintenant comme la marche : la liste complète hors combat quand la carte l'a.
    /// </summary>
    [Collection("MapManager")]
    public class CaseAuChargementTests
    {
        private const long Carte = 990000199;

        // Seule la carte d'essai est posée puis retirée : les listes du monde restent celles des autres tests
        // (MarchableTests les lit en parallèle, hors de la collection MapManager).
        private static T Avec<T>(HashSet<int>? complete, List<int> rognee, System.Func<T> f)
        {
            try
            {
                if (complete != null) MapManager.RoleplayCells[Carte] = complete;
                else MapManager.RoleplayCells.Remove(Carte);
                MapManager.WalkableCells[Carte] = rognee;
                return f();
            }
            finally
            {
                MapManager.RoleplayCells.Remove(Carte);
                MapManager.WalkableCells.Remove(Carte);
            }
        }

        [Fact]
        public void Une_case_du_bord_marchable_hors_combat_est_gardee()
            => Assert.Equal(22, Avec(new HashSet<int> { 22, 92 }, new List<int> { 92 },
                                     () => MapManager.CaseAuChargement(Carte, 22)));

        [Fact]
        public void Une_case_hors_de_la_liste_complete_est_remplacee()
            => Assert.Equal(92, Avec(new HashSet<int> { 92 }, new List<int> { 92 },
                                     () => MapManager.CaseAuChargement(Carte, 22)));

        [Fact]
        public void Sans_liste_complete_la_liste_rognee_juge_comme_avant()
            => Assert.Equal(92, Avec(null, new List<int> { 92 }, () => MapManager.CaseAuChargement(Carte, 22)));
    }
}
