using Astresang.Server.Handlers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-45 : un sort à portée non modifiable ignore la portée du personnage (bonus comme
    /// retraits), comme sur l'officiel ; un sort à portée modifiable peut tomber sous sa portée minimale.
    /// </summary>
    public sealed class PorteeModifiableTests
    {
        [Theory]
        [InlineData(516L, false)]   // Absorption du Sacrieur : lancer en ligne de vue, portée fixe
        [InlineData(512L, false)]
        [InlineData(580L, true)]    // Ronce du Sadida
        [InlineData(596L, true)]    // Flèche Glacée du Cra
        [InlineData(64L, true)]
        public void LeBit64DitSiLaPorteeSeModifie(long flags, bool attendu)
            => Assert.Equal(attendu, FightHandler.EsPorteeModifiable(flags));

        [Fact]
        public void UnRetraitDePorteeNeToucheQueLesSortsModifiables()
        {
            // Tour de Solar : -6 PO. Un sort 1-6 à portée fixe reste à 6 ; à portée modifiable, il tombe à 0.
            Assert.Equal(6, FightHandler.AlcanceMaximoEfectivo(6, modificable: false, porteeDuPerso: -6, delHechizo: 0));
            Assert.Equal(0, FightHandler.AlcanceMaximoEfectivo(6, modificable: true, porteeDuPerso: -6, delHechizo: 0));
        }

        [Fact]
        public void UnBonusDePorteeNAllongeQueLesSortsModifiables()
        {
            Assert.Equal(5, FightHandler.AlcanceMaximoEfectivo(5, modificable: false, porteeDuPerso: 4, delHechizo: 0));
            Assert.Equal(9, FightHandler.AlcanceMaximoEfectivo(5, modificable: true, porteeDuPerso: 4, delHechizo: 0));
        }

        [Fact]
        public void CeQuiViseCeSortLaCompteToujours()
            => Assert.Equal(8, FightHandler.AlcanceMaximoEfectivo(6, modificable: false, porteeDuPerso: -3, delHechizo: 2));
    }
}
