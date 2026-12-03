using AstresangFix.Astresang;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Le sac ouvert avec l'HDV se pose à côté de lui (étape D1b-22, mod) : le calcul de la place
    /// (<see cref="HdvInventairePlace"/>), sans Unity.
    /// </summary>
    public class HdvInventairePlaceTests
    {
        private const float Ecran = 1920f, Marge = 8f;

        [Fact]
        public void SacParDessus_VaADroiteSiPlace()
        {
            // HDV 300..1100, sac 600..1000 : à droite, à 1108.
            float dx = HdvInventairePlace.Decalage(300, 800, 600, 400, Ecran, Marge);
            Assert.Equal(1108f - 600f, dx);
        }

        [Fact]
        public void PasDePlaceADroite_VaAGauche()
        {
            // HDV 700..1700 : à droite 1708 + 400 > 1920 ; à gauche 700 - 8 - 400 = 292.
            float dx = HdvInventairePlace.Decalage(700, 1000, 900, 400, Ecran, Marge);
            Assert.Equal(292f - 900f, dx);
        }

        [Fact]
        public void PasDePlaceNullePart_ContreLeBordLePlusLibre()
        {
            // HDV 100..1700 : 220 de libre à droite, 100 à gauche → sac contre le bord droit (1520).
            float dx = HdvInventairePlace.Decalage(100, 1600, 500, 400, Ecran, Marge);
            Assert.Equal(1520f - 500f, dx);
            // HDV 300..1900 : 20 à droite, 300 à gauche → contre le bord gauche.
            dx = HdvInventairePlace.Decalage(300, 1600, 500, 400, Ecran, Marge);
            Assert.Equal(-500f, dx);
        }

        [Fact]
        public void SacDejaACote_NeBougePas()
        {
            Assert.Equal(0f, HdvInventairePlace.Decalage(300, 800, 1200, 400, Ecran, Marge));
            Assert.Equal(0f, HdvInventairePlace.Decalage(800, 800, 100, 400, Ecran, Marge));
            // Bord contre bord : pas un chevauchement.
            Assert.Equal(0f, HdvInventairePlace.Decalage(300, 800, 1100, 400, Ecran, Marge));
        }

        [Theory]
        [InlineData(float.NaN, 800, 600, 400, 1920)]
        [InlineData(300, 0, 600, 400, 1920)]
        [InlineData(300, 800, 600, 0, 1920)]
        [InlineData(300, 800, 600, 400, 0)]
        [InlineData(300, 800, float.PositiveInfinity, 400, 1920)]
        public void ValeurAbsurde_LeJeuGardeSaPlace(float hx, float hl, float sx, float sl, float e)
        {
            Assert.Equal(0f, HdvInventairePlace.Decalage(hx, hl, sx, sl, e, Marge));
        }

        [Fact]
        public void MargeNegative_CommeZero()
        {
            float dx = HdvInventairePlace.Decalage(300, 800, 600, 400, Ecran, -50);
            Assert.Equal(1100f - 600f, dx);
        }
    }
}
