using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    [Collection("MapManager")]
    public class CollisionDesBossTests
    {
        [Theory]
        [InlineData(2924, 673, true)]
        [InlineData(2924, 673, false)]
        public async Task Le_souffle_ouvre_la_phase_si_l_allie_heurte_le_boss(int monstre, int conduite, bool touche)
        {
            var combat = new FightInstance(1, 1);
            var boss = new Fighter
            {
                Id = -1, MonsterId = monstre, IsMonster = true, Level = 190, MaxHP = 1000, CurrentHP = 1000,
                CellId = MapGeometry.PointToCell(14, 0),
            };
            var allie = new Fighter
            {
                Id = 1, Level = 200, MaxHP = 1000, CurrentHP = 1000,
                CellId = MapGeometry.PointToCell(13, 0),
            };
            var lanceur = new Fighter
            {
                Id = 2, Level = 200, MaxHP = 1000, CurrentHP = 1000,
                CellId = MapGeometry.PointToCell(11, 0),
            };
            combat.AddMonster(boss);
            combat.AddPlayer(allie);
            combat.AddPlayer(lanceur);
            await FightHandler.AplicarEfectosAsync(null, combat, boss, conduite, 1, boss,
                EffectEngine.AlLanzar, boss.CellId, conducta: true);
            Assert.True(boss.Buffs.TieneEstado(Vagues.EtatInvulnerable));

            var centre = touche ? MapGeometry.PointToCell(12, 0) : MapGeometry.PointToCell(13, -1);
            await FightHandler.AplicarEfectosAsync(null, combat, lanceur, 13116, 1, null,
                EffectEngine.AlLanzar, centre);

            Assert.Equal(!touche, boss.Buffs.TieneEstado(Vagues.EtatInvulnerable));
        }

        [Fact]
        public void Le_banc_choisit_le_centre_oppose_au_boss()
        {
            int pousse = MapGeometry.PointToCell(13, 0);
            int boss = MapGeometry.PointToCell(14, 0);
            int centre = MapGeometry.PointToCell(12, 0);
            Assert.Equal(centre, Assert.Single(BancRejeu.CentresDePoussee(pousse, boss,
                new() { pousse, boss, centre }, new() { boss })));
        }

        [Fact]
        public async Task La_conduite_du_Mansot_arme_la_reaction_au_soin_apres_la_premiere_ronde()
        {
            var combat = new FightInstance(2, 1);
            var boss = new Fighter
            {
                Id = -1, MonsterId = 2848, IsMonster = true, MaxHP = 1000, CurrentHP = 1000,
                CellId = MapGeometry.PointToCell(14, 0),
            };
            var soigne = new Fighter
            {
                Id = 1, MaxHP = 1000, CurrentHP = 900, CellId = MapGeometry.PointToCell(13, 0),
            };
            var soigneur = new Fighter
            {
                Id = 2, MaxHP = 1000, CurrentHP = 1000, CellId = MapGeometry.PointToCell(11, 0),
            };
            combat.AddMonster(boss);
            combat.AddPlayer(soigne);
            combat.AddPlayer(soigneur);
            await FightHandler.AplicarEfectosAsync(null, combat, boss, 2607, 1, boss,
                EffectEngine.AlLanzar, boss.CellId, conducta: true);
            Assert.True(boss.Buffs.TieneEstado(Vagues.EtatInvulnerable));
            soigne.Buffs.BarrerEnganches(combat.RoundNumber + 2);
            Assert.Contains(soigne.Buffs.ActiveSpells, b => b.Hechizo == 2608);

            await FightHandler.AplicarEfectosAsync(null, combat, soigneur, 25840, 1, soigne,
                EffectEngine.AlLanzar, soigne.CellId);

            Assert.False(boss.Buffs.TieneEstado(Vagues.EtatInvulnerable));
        }
    }
}
