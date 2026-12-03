using System;
using System.IO;
using Astresang.Server.Network;
using Thrift.Transport;
using Xunit;

namespace Astresang.Tests.Network
{
    /// <summary>
    /// D1b-165 : « [Zaap] Erreur de traitement Thrift : AggregateException » s'écrivait à chaque sortie du jeu. La
    /// connexion coupée par le jeu qui se ferme est une fin normale ; une vraie erreur reste une erreur.
    /// </summary>
    public class ZaapFinDeConnexionTests
    {
        [Fact]
        public void La_connexion_coupee_par_le_jeu_est_une_fin_normale_meme_enveloppee()
        {
            Assert.True(ZaapServer.FinDeConnexion(new TTransportException(TTransportException.ExceptionType.EndOfFile, "fin")));
            Assert.True(ZaapServer.FinDeConnexion(new AggregateException(new IOException("coupée"))));
            Assert.True(ZaapServer.FinDeConnexion(new AggregateException(new AggregateException(
                new TTransportException(TTransportException.ExceptionType.NotOpen, "fermée")))));
            Assert.True(ZaapServer.FinDeConnexion(new OperationCanceledException()));
        }

        [Fact]
        public void Une_vraie_erreur_reste_une_erreur()
        {
            Assert.False(ZaapServer.FinDeConnexion(new InvalidOperationException("bug")));
            Assert.False(ZaapServer.FinDeConnexion(new AggregateException(new NullReferenceException())));
            Assert.False(ZaapServer.FinDeConnexion(new AggregateException(new IOException("coupée"), new FormatException())));
            Assert.IsType<NullReferenceException>(ZaapServer.Interieure(new AggregateException(new NullReferenceException())));
        }
    }
}
