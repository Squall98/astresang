using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Effet 1104 posé sur la cible (masque a,A) : c'est le lanceur qui saute de l'autre côté de la cible
    /// (Téléportation du Xélor, Boussole, Exode…, une trentaine de sorts). Avant (étape D1b-233), la cible se
    /// reflétait autour d'elle-même et personne ne bougeait. Une ligne 1104 en « C » (Pivot) ne change pas.
    /// </summary>
    public class TeleportationDuLanceurTests
    {
        private const int Teleportation = 13249;
        private const int Pivot = 13410;

        private static Fighter Vivo(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, Level = 200,
            MaxHP = 500, CurrentHP = 500, MaxAP = 12, CurrentAP = 12,
        };

        [Fact]
        public void Teleportation_envoie_le_lanceur_de_l_autre_cote_de_la_cible()
        {
            int cibleCase = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(300, c) == 2
                                                                && MapGeometry.Reflejar(300, c) >= 0);
            var fight = new FightInstance(1, 1);
            var xelor = Vivo(10, 0, 300);
            var cible = Vivo(-1, 1, cibleCase);
            cible.IsMonster = true;
            fight.AddPlayer(xelor);
            fight.AddMonster(cible);
            int attendu = MapGeometry.Reflejar(300, cibleCase);

            EffectEngine.Resolver(fight, xelor, Teleportation, 1, cible, EffectEngine.AlLanzar, fight.RoundNumber,
                                  celdaApuntada: cibleCase);

            Assert.Equal(attendu, xelor.CellId);
            Assert.Equal(cibleCase, cible.CellId);
        }

        [Fact]
        public void Pivot_garde_la_case_visee_pour_pivot()
        {
            int cibleCase = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(300, c) == 1
                                                                && MapGeometry.Reflejar(300, c) >= 0);
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var cible = Vivo(-1, 1, cibleCase);
            cible.IsMonster = true;
            fight.AddPlayer(lanceur);
            fight.AddMonster(cible);

            EffectEngine.Resolver(fight, lanceur, Pivot, 1, cible, EffectEngine.AlLanzar, fight.RoundNumber,
                                  celdaApuntada: cibleCase);

            Assert.Equal(MapGeometry.Reflejar(300, cibleCase), lanceur.CellId);
        }
    }
}
