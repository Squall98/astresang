using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using System.Linq;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Les 18 marchands du tournoi : plus au zaap d'Amakna, ils vivent dans une salle sans voisine,
    /// où l'on n'entre que par .shop. Le staff y va toujours ; les joueurs, seulement réglage allumé.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class VendeursDuTournoiTests
    {
        private const long Salle = 146803712;
        private const long Zaap = 88212759;
        private static readonly int[] LesDixHuit =
        {
            5517, 7377, 7378, 7374, 5549, 5550, 5551, 7574, 7025,
            5548, 5546, 5545, 5547, 5543, 5544, 5520, 5542, 5528,
        };

        private static void Avec(string ouverte, System.Action verifier)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.True(s.Changer(Vendors.ClaveSalaAbierta, ouverte, "essai").Ok);
            ReglagesServeur.Remplacer(s);
            try { Vendors.Initialize(); verifier(); }
            finally { ReglagesServeur.Remplacer(null); Vendors.Initialize(); }
        }

        [Fact]
        public void Les_dix_huit_vivent_dans_la_salle_et_ne_sont_pas_coupes()
            => Avec("false", () =>
            {
                Assert.Equal(Salle, Vendors.MapaSala);
                Assert.Equal(Zaap, Vendors.MapaVuelta);
                Assert.All(LesDixHuit, npc =>
                {
                    Assert.Equal(Salle, Vendors.PlacementOf(npc)!.Value.Map);
                    Assert.False(Vendors.IsAbsorbed(npc));
                });
            });

        [Fact]
        public void Chacun_a_sa_case()
            => Avec("false", () => Assert.Equal(LesDixHuit.Length,
                LesDixHuit.Select(npc => Vendors.PlacementOf(npc)!.Value.Cell).Distinct().Count()));

        [Fact]
        public void Fermee_un_joueur_n_entre_pas_mais_peut_sortir()
            => Avec("false", () =>
            {
                Assert.False(Vendors.ShopLibre(Zaap));
                Assert.True(Vendors.ShopLibre(Salle));
            });

        [Fact]
        public void Ouverte_un_joueur_entre()
            => Avec("true", () => Assert.True(Vendors.ShopLibre(Zaap)));

        [Fact]
        public void Le_reglage_est_coupe_au_depart_et_signale_en_production()
        {
            var r = ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly).Single(x => x.Cle == Vendors.ClaveSalaAbierta);
            Assert.False(ReglagesServeur.Booleen(Vendors.ClaveSalaAbierta));
            Assert.True(r.EstDangereux("true"));
        }

        [Fact]
        public void La_commande_reste_du_staff_par_defaut()
            => Assert.Equal("objets.donner_courant", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".shop", ""));

        [Fact]
        public void Les_boutiques_a_pieces_restent_coupees_avec_la_monnaie()
            => Avec("false", () => Assert.All(new[] { 7562, 7563, 7564, 7565, 7566 }, npc => Assert.True(Vendors.IsAbsorbed(npc))));

        [Fact]
        public void Les_regroupes_restent_absorbes()
            => Avec("false", () => Assert.True(Vendors.IsAbsorbed(5541)));
    }
}
