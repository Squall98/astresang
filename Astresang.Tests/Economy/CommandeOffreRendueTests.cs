using Astresang.Server.Handlers;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-119 (lot J01B, INV-142) : en commande, un objet que le forgemage remet de la table dans l'offre
    /// revient avec la quantité que le client offrait, au plus ce qu'il lui en reste ; jamais toute la pile du sac.
    /// </summary>
    public sealed class CommandeOffreRendueTests
    {
        private static Commission Commande() => new Commission { CrafterId = 1, CustomerId = 2, SkillId = 166 };

        [Fact]
        public void Une_rune_offerte_sur_cinquante_revient_une()
        {
            var c = Commande();
            c.OffertAvantLaTable[10] = 1;
            Assert.Equal(1, CommissionHandler.QuantiteRendue(c, 10, dansLeSac: 50));
            Assert.False(c.OffertAvantLaTable.ContainsKey(10));   // oubliée une fois rendue
        }

        [Fact]
        public void Des_runes_usees_sur_la_table_reviennent_au_plus_ce_qui_reste()
        {
            var c = Commande();
            c.OffertAvantLaTable[11] = 5;
            Assert.Equal(3, CommissionHandler.QuantiteRendue(c, 11, dansLeSac: 3));
        }

        [Fact]
        public void L_objet_a_forger_separe_revient_seul()
        {
            // Offert en pile de 4, monté seul ; la première rune l'a séparé (il reste 1 sous son uid).
            var c = Commande();
            c.OffertAvantLaTable[12] = 4;
            Assert.Equal(1, CommissionHandler.QuantiteRendue(c, 12, dansLeSac: 1));
            // Sans rune, la pile entière est toujours là : il revient avec ce qui était offert.
            c.OffertAvantLaTable[13] = 2;
            Assert.Equal(2, CommissionHandler.QuantiteRendue(c, 13, dansLeSac: 4));
        }

        [Fact]
        public void Sans_trace_de_l_offre_il_revient_un_seul()
        {
            Assert.Equal(1, CommissionHandler.QuantiteRendue(Commande(), 14, dansLeSac: 40));
        }
    }
}
