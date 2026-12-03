using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-248 : des sorts que le banc notait KO parce qu'il ne prépare pas ce qu'ils
    /// demandent (un état sur la cible, un portail déjà posé). Le moteur, lui, les applique.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class SortsAutresClassesTests
    {
        private const int DrainElementaire = 13672, EtatTerrestre = 292, VolDeForce = 271;
        private const int Errance = 14604, Interruption = 14607;

        private static Fighter Combattant(long id, int team, int cell, bool monstre) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 100000, CurrentHP = 100000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = monstre, MonsterId = monstre ? 31 : 0,
        };

        [Fact]
        public async Task Drain_Elementaire_vole_selon_l_etat_elementaire_de_la_cible()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Combattant(10, 0, 300, false);
            var ennemi = Combattant(-1, 1, MapGeometry.GetNeighbors(300).First(), true);
            fight.AddPlayer(lanceur);
            fight.AddOpponent(ennemi);

            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, DrainElementaire, 1, ennemi, EffectEngine.AlLanzar, ennemi.CellId);
            Assert.DoesNotContain(ennemi.Buffs.Puestos, b => b.EffectId == VolDeForce);   // sans état : rien

            ennemi.Buffs.PonerEstado(EtatTerrestre);
            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, DrainElementaire, 1, ennemi, EffectEngine.AlLanzar, ennemi.CellId);
            Assert.Contains(ennemi.Buffs.Puestos, b => b.EffectId == VolDeForce);
        }

        [Fact]
        public async Task Interruption_ferme_le_portail_pose_par_Errance()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Combattant(10, 0, 300, false);
            fight.AddPlayer(lanceur);
            fight.AddOpponent(Combattant(-1, 1, 100, true));
            int cellule = MapGeometry.GetNeighbors(300).First();

            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, Errance, 1, null, EffectEngine.AlLanzar, cellule);
            var portail = Assert.Single(fight.Portails);
            Assert.True(portail.Ouvert);

            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, Interruption, 1, lanceur, EffectEngine.AlLanzar, lanceur.CellId);
            Assert.False(Assert.Single(fight.Portails).Ouvert);
        }
    }
}
