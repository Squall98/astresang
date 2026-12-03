using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Alignements;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-245 : l'interrupteur JcJ de la fiche d'alignement (hnu) à la place de .ailes.</summary>
    public class FenetreAlignementTests
    {
        [Fact]
        public void L_interrupteur_hnu_se_lit_vrai_pour_deployer_et_absent_pour_replier()
        {
            byte[] deployer = ConnectionProtocol.Push(RoutesAlignement.OpInterrupteurJcj, Pb.New().Var(1, 1).Build());
            byte[] replier = ConnectionProtocol.Push(RoutesAlignement.OpInterrupteurJcj, Pb.New().Build());
            Assert.True(RoutesAlignement.Montrer(deployer));
            Assert.False(RoutesAlignement.Montrer(replier));
            // Un autre message n'est pas l'interrupteur.
            Assert.False(RoutesAlignement.Montrer(ConnectionProtocol.Push("hnv", Pb.New().Var(1, 1).Build())));
        }

        [Fact]
        public void La_fiche_d_alignement_declare_sa_route_hnu_dans_le_monde()
        {
            var route = Assert.Single(new RoutesAlignement().Messages());
            Assert.Equal("hnu", route.Type);
            Assert.True(route.DansLeMonde);
            Assert.Null(route.Prend);
        }

        [Fact]
        public async Task Un_neutre_ou_un_combattant_ne_bascule_pas_ses_ailes()
        {
            var session = GameSession.SinSocket();
            using var contexte = SessionContext.Push(session);
            var etat = session.State;
            etat.CharacterId = 1;
            etat.Alignement = EtatAlignement.Neutre;
            Assert.False(await HonneurEtAiles.BasculerAsync(null!, etat, true));

            etat.Alignement = new EtatAlignement(1, 10, false);
            etat.IsInFight = true;
            Assert.False(await HonneurEtAiles.BasculerAsync(null!, etat, true));
            Assert.False(etat.Alignement.Ailes);
        }
    }
}
