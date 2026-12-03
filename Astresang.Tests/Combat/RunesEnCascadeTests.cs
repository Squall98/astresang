using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// D1b-236 : le sort 8916 pose deux runes qui lancent 8916, puis active les runes. Chaque activation créait les
    /// runes de la suivante : récursion sans fin, dépassement de pile, serveur tombé (Rainikrone, 29/11 9 h 49).
    /// Test de non-blocage seulement : lancé hors d'un début de tour, il ne reproduit pas la cascade (il passe
    /// aussi sans la correction) ; la preuve est le rejeu au bot de la carte 179438082.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class RunesEnCascadeTests
    {
        private static Fighter Combattant(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 50000, CurrentHP = 50000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, MonsterId = team == 1 ? 4946 : 0,
        };

        [Fact]
        public async Task Une_rune_qui_relance_son_propre_sort_ne_boucle_pas()
        {
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, 300);
            var joueur = Combattant(10, 0, 200);
            fight.AddMonster(monstre);
            fight.AddPlayer(joueur);
            fight.StartFight();

            var lancer = (Task)typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object?[] { null, fight, monstre, 8916, 2, monstre, monstre.CellId, EffectEngine.AlLanzar,
                                              SpellEffects.De(8916, 2), false, -1, false, false })!;
            var fini = await Task.WhenAny(lancer, Task.Delay(30000));
            Assert.Same(lancer, fini);
            await lancer;
            // Une seule génération de runes : celles posées par le lancer, pas une par activation.
            Assert.InRange(fight.Glifos.Count(g => g.Tipo == 2022), 0, 4);
        }
    }
}
