using System;
using Astresang.Server.Ajouts.VentePnj;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-119 (lot J01B, INV-325) : le plafond du rachat au PNJ tient aussi compte d'une boutique à jetons dont
    /// la monnaie s'achète en kamas (jetons × prix du jeton). Sans cette route, aucun plafond de plus.
    /// </summary>
    /// <remarks>Les crochets de <see cref="PrixRachat"/> sont statiques et partagés avec VentePnjTests : même collection (D1b-270w).</remarks>
    [Collection("PrixRachat")]
    public sealed class RachatParJetonsTests : IDisposable
    {
        private const int Objet = 9_119_501;

        public void Dispose() => PrixRachat.Oublier();

        [Fact]
        public void Un_objet_paye_en_jetons_achetables_ne_se_revend_pas_plus_cher()
        {
            PrixRachat.LireModele = _ => 100_000;          // rachat officiel : 10 000
            PrixRachat.CoutParJetons = _ => 3 * 1;         // 3 jetons à 1 kama
            Assert.Equal(3, PrixRachat.De(Objet));
        }

        [Fact]
        public void Sans_route_en_kamas_le_rachat_officiel_reste()
        {
            PrixRachat.LireModele = _ => 100_000;
            PrixRachat.CoutParJetons = _ => null;          // la monnaie ne s'achète pas en kamas (cas d'aujourd'hui)
            Assert.Equal(10_000, PrixRachat.De(Objet));
        }

        [Fact]
        public void Un_cout_en_jetons_plus_haut_que_le_rachat_ne_change_rien()
        {
            PrixRachat.LireModele = _ => 1_000;            // rachat : 100
            PrixRachat.CoutParJetons = _ => 5_000;
            Assert.Equal(100, PrixRachat.De(Objet));
        }

        [Theory]
        [InlineData(3, 7, 21)]
        [InlineData(-2, 7, 0)]
        [InlineData(long.MaxValue, 2, long.MaxValue)]   // ne déborde pas
        public void Le_cout_en_kamas_d_un_achat_en_jetons(long jetons, long prix, long attendu)
            => Assert.Equal(attendu, PrixRachat.CoutEnKamas(jetons, prix));

        [Fact]
        public void La_vraie_boutique_a_jetons_d_aujourd_hui_n_ouvre_aucune_boucle()
        {
            // La monnaie maison (20440) n'est vendue par aucun PNJ contre des kamas : pas de plafond par jetons.
            PrixRachat.Oublier();
            Assert.Null(PrixRachat.CoutParJetons(Objet));
        }
    }
}
