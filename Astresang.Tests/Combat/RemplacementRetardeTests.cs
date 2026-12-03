using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-233, lot D1b-233l : effet 405 (« tue la cible et la remplace par l'invocation ») avec un délai. L'arbre
    /// feuillu du Sadida (5901, 5900) lance 13540, « 405 a,P,e8 → 5894 grade 2, délai 2 », à côté d'un 950 et d'un
    /// 1017 du même délai. Avant, le 405 partait au lancer : l'arbre feuillu redevenait arbre dans le même lancer. Il
    /// attend sa ronde, comme le 141 et le 406. Les lignes sont celles du catalogue.
    /// </summary>
    public class RemplacementRetardeTests
    {
        private const int SortDeLArbreFeuillu = 13540, Arbre = 5894;

        private static (FightInstance, Fighter) ArbreFeuillu()
        {
            var fight = new FightInstance(233921, 1);
            var sadida = new Fighter
            {
                Id = 10, TeamId = 0, CellId = 300, Level = 200, MaxHP = 5000, CurrentHP = 5000, MaxAP = 12, CurrentAP = 12,
            };
            var arbre = new Fighter
            {
                Id = -4, TeamId = 0, CellId = 302, Level = 200, MaxHP = 500, CurrentHP = 500,
                IsMonster = true, MonsterId = 5901, Invocador = sadida.Id,
            };
            fight.AddPlayer(sadida);
            fight.AddMonster(arbre);
            return (fight, arbre);
        }

        [Fact]
        public void Au_lancer_l_arbre_feuillu_n_est_pas_remplace()
        {
            var (fight, arbre) = ArbreFeuillu();

            var sorties = EffectEngine.Resolver(fight, arbre, SortDeLArbreFeuillu, 1, arbre, EffectEngine.AlLanzar,
                                                fight.RoundNumber, celdaApuntada: arbre.CellId);

            Assert.DoesNotContain(sorties, o => o.Fulmina && o.Sobre == arbre);
            Assert.Contains(arbre.Buffs.Puestos, b => b.EffectId == 405 && b.Pendiente && b.Dado == Arbre && b.Cara == 2);
        }

        [Fact]
        public void A_sa_ronde_le_remplacement_part_sans_laisser_d_envoutement()
        {
            var (fight, arbre) = ArbreFeuillu();
            int ronde = fight.RoundNumber;

            EffectEngine.Resolver(fight, arbre, SortDeLArbreFeuillu, 1, arbre, EffectEngine.AlLanzar,
                                  ronde, celdaApuntada: arbre.CellId);

            Assert.DoesNotContain(EffectEngine.ActivateDuePending(fight, ronde + 1), r => r.Waiting.EffectId == 405);
            var parti = Assert.Single(EffectEngine.ActivateDuePending(fight, ronde + 2), r => r.Waiting.EffectId == 405);
            Assert.True(parti.Replaces);
            Assert.Null(parti.Live);
            Assert.Equal(arbre, parti.Target);
        }
    }
}
