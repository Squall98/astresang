using Astresang.Protocol;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Network
{
    /// <summary>
    /// D1a-51 : la répartition du capital (krc) arrive du jeu sur la racine f2 ; elle était lue sur la
    /// racine f1, donc jamais, et chaque demande remettait toutes les caractéristiques à zéro.
    /// </summary>
    public class CapitalKrcTests
    {
        private static byte[] DuClient(byte[] contenu)
        {
            // f2 { f1 { f1: type_url, f2: contenu }, f2: -1 } : la forme de tous les messages du jeu.
            var any = Pb.New().Str(1, Op.Uri(Op.Krc)).Bytes(2, contenu);
            return Pb.New().Msg(2, Pb.New().Msg(1, any).Var(2, -1)).Build();
        }

        [Fact]
        public void La_repartition_envoyee_par_le_jeu_est_lue()
        {
            byte[] contenu = Pb.New().Var(4, 995).Build();
            Assert.Equal(contenu, ConnectionProtocol.ReadPayload(DuClient(contenu), Op.Krc));
        }

        [Fact]
        public void Une_autre_trame_ne_donne_rien_et_ne_peut_donc_rien_remettre_a_zero()
        {
            Assert.Null(ConnectionProtocol.ReadPayload(new byte[] { 0x12, 0x00 }, Op.Krc));
        }
    }
}
