using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120, point 6 du tri des donjons : le déclencheur « MA » (le porteur est attiré) ne partait
    /// jamais. Le sort 5705 du catalogue donne l'état 272 sous MA seul.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class DeclencheurAttireTests
    {
        private const int SousMA = 5705, Etat = 272, SortQuiDeplace = 990_111;

        [Theory]
        [InlineData(EffectSupport.Pull, true)]
        [InlineData(EffectSupport.Push, false)]     // poussé n'est pas attiré
        public async Task MA_part_quand_le_porteur_est_attire(int effet, bool part)
        {
            var fight = new FightInstance(1, 1);
            const int depart = 300;
            var porteur = new Fighter { Id = -1, CellId = depart, IsMonster = true, Level = 100, MaxHP = 5000, CurrentHP = 5000 };
            var joueur = new Fighter { Id = 10, Level = 100, MaxHP = 5000, CurrentHP = 5000 };
            fight.AddOpponent(porteur);
            fight.AddPlayer(joueur);
            var voisine = MapGeometry.GetNeighbors(depart).First();
            joueur.CellId = MapGeometry.GetNeighbors(voisine)
                .First(c => MapGeometry.Distance(c, depart) == 2 && MapGeometry.GetNeighbors(depart).Count(v => MapGeometry.Distance(v, c) == 1) == 1);
            await (Task)typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[]
                {
                    null!, fight, porteur, SousMA, 1, porteur, porteur.CellId, EffectEngine.AlLanzar,
                    SpellEffects.De(SousMA, 1), false, -1, false, false,
                })!;
            Assert.False(porteur.Buffs.TieneEstado(Etat));

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, SortQuiDeplace, 1, porteur, EffectEngine.AlLanzar,
                porteur.CellId, tirada: new[]
                {
                    new SpellEffect
                    {
                        EffectId = effet, EffectUid = 990_111, DiceNum = 1, TargetMask = "a,A", Triggers = "I",
                        Forma = 'P', Tamano = 1,
                    },
                });

            Assert.NotEqual(depart, porteur.CellId);
            Assert.Equal(part, porteur.Buffs.TieneEstado(Etat));
        }
    }
}
