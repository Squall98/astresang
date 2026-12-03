using System;
using System.Linq;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Protocol;
using Xunit;

namespace Astresang.Tests.Hdv
{
    /// <summary>
    /// Étape D1b-199 : après une vente, la fenêtre de vente du vendeur restait à « 1/380 lot en vente ». Le lot vendu
    /// sort de sa fenêtre (ken, comme un retrait) quand elle est ouverte sur le même HDV ; sinon, l'avis seul.
    /// </summary>
    public sealed class HdvAvisVendeurTests
    {
        private static readonly MagasinHdv.Offre Vendue = new(1, 1261, 7, 8, 21000001, 289, 10, 500, "[]", 0, 7200);

        private static EtatHdv Etat(int hdv, bool vente)
            => new() { Ouvert = new HotelsDeVente.Hdv(hdv, 1, 0, "essai", Array.Empty<int>()), Vente = vente };

        [Fact]
        public void La_fenetre_de_vente_ouverte_perd_le_lot_vendu()
        {
            var messages = GestesHdv.AvisDeVente(Etat(1261, vente: true), Vendue, "fr");

            Assert.Equal(new[] { Op.Lqn, ProtocoleHdv.OffreRetiree }, messages.Select(m => m.Op).ToArray());
            Assert.Equal(ProtocoleHdv.OffreSortie(Vendue.Uid), messages[1].Corps);
        }

        [Theory]
        [InlineData(1261, false)]   // onglet Acheter : pas de liste de ses lots à l'écran
        [InlineData(1262, true)]    // autre HDV : ce lot n'y est pas
        public void Ailleurs_le_vendeur_n_a_que_l_avis(int hdv, bool vente)
        {
            var messages = GestesHdv.AvisDeVente(Etat(hdv, vente), Vendue, "fr");
            Assert.Equal(new[] { Op.Lqn }, messages.Select(m => m.Op).ToArray());
        }

        [Fact]
        public void Sans_hdv_ouvert_le_vendeur_n_a_que_l_avis()
            => Assert.Equal(new[] { Op.Lqn }, GestesHdv.AvisDeVente(null, Vendue, "fr").Select(m => m.Op).ToArray());
    }
}
