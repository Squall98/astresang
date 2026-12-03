using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// D1b-165 : « chaque consultation vous coûtera #1 kamas » s'affichait avec un trou. La question du banquier porte
    /// maintenant son paramètre (ios f3, texte répété, champ <c>fqll</c> du protocole 3.6.10.10).
    /// </summary>
    public class PhraseDuBanquierTests
    {
        [Fact]
        public void La_question_porte_ses_parametres_en_f3()
        {
            byte[] ios = ConnectionProtocol.BuildNpcQuestion(318, new long[] { 5422 }, null, new[] { "3" });
            // f1 = 318 ; f2 { f1 = 5422 } ; f3 = "3"
            Assert.Equal("08be02120308ae2a1a0133", System.Convert.ToHexString(ios).ToLowerInvariant());
        }

        [Fact]
        public void Sans_parametre_de_question_rien_ne_change()
        {
            Assert.Equal(ConnectionProtocol.BuildNpcQuestion(318, new long[] { 5422 }, null),
                         ConnectionProtocol.BuildNpcQuestion(318, new long[] { 5422 }, null, null));
        }

        [Fact]
        public void Un_compte_inconnu_n_a_rien_a_payer()
            => Assert.Equal(0, Astresang.Server.Ajouts.Banque.Banque.PrixOuverture(0));
    }
}
