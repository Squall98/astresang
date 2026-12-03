using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120, KO du banc des sorts de D1a-90 : une invocation tirée au sort (370 : 80 % / 20 %) ne met
    /// qu'une créature, et la capacité comptait les deux issues : un joueur à 1 invocation ne la lançait jamais.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class InvocationTireeAuSortTests
    {
        private const int Cout = 3;

        private static async Task<(bool Paye, int Pa)> Payer(SpellEffect[] lignes)
        {
            var fight = new FightInstance(1, 1) { Dado = new DadoDeCombate(1) };
            var joueur = new Fighter { Id = 10, CurrentHP = 100, CurrentAP = 6 };
            fight.AddPlayer(joueur);
            var (paye, _) = await FightHandler.TryPayCastCostAsync(fight, joueur, lignes, Cout, _ => Task.CompletedTask);
            return (paye, joueur.CurrentAP);
        }

        [Theory]
        [InlineData(370, 1)]
        [InlineData(370, 2)]
        [InlineData(370, 3)]
        [InlineData(373, 1)]
        [InlineData(373, 2)]
        [InlineData(373, 3)]
        [InlineData(24027, 1)]
        [InlineData(24027, 2)]
        [InlineData(24028, 1)]
        [InlineData(24028, 2)]
        public async Task Une_invocation_tiree_au_sort_ne_prend_qu_une_place(int sort, int grade)
        {
            var combat = new FightInstance(1, 1);
            var joueur = new Fighter { Id = 10, CurrentHP = 100, CurrentAP = 6 };
            combat.AddPlayer(joueur);
            var (paye, effets) = await FightHandler.TryPayCastCostAsync(combat, joueur,
                EffectEngine.EfectosDeLaTirada(sort, grade, false), Cout, _ => Task.CompletedTask);
            Assert.True(paye);
            Assert.Equal(6 - Cout, joueur.CurrentAP);
            var invocation = Assert.Single(effets, e => EffectEngine.EsInvocacion(e.EffectId));
            var consequences = EffectEngine.Resolver(combat, joueur, sort, grade, joueur, EffectEngine.AlLanzar,
                                                     combat.RoundNumber, celdaApuntada: 301, efectosSorteados: effets);
            Assert.Equal(invocation.DiceNum, Assert.Single(consequences, c => c.Invoca != 0).Invoca);
        }

        [Fact]
        public async Task Deux_invocations_sures_prennent_toujours_deux_places()
        {
            var lignes = new[] { 246, 2630 }.Select(m => new SpellEffect
            {
                EffectId = EffectSupport.Summon, DiceNum = m, Triggers = EffectEngine.AlLanzar,
            }).ToArray();

            Assert.Equal((false, 6), await Payer(lignes));
        }

        [Fact]
        public async Task Une_issue_ecartee_ne_prend_aucune_place()
        {
            var lignes = new[]
            {
                new SpellEffect { EffectId = EffectSupport.Summon, DiceNum = 246, Triggers = EffectEngine.AlLanzar },
                new SpellEffect { EffectId = EffectSupport.Summon, DiceNum = 2630, Triggers = EffectEngine.AlLanzar,
                                  Probabilidad = double.Epsilon },
            };

            Assert.Equal((true, 6 - Cout), await Payer(lignes));
        }
    }
}
