using System.Text;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Connexion du chat (D1a-44) : le client lit des trames dont la longueur se compte elle-même
/// (4 octets de longueur + 1 octet de type + contenu). Avant, la réponse d'entrée annonçait 16
/// au lieu de 21 et le client coupait (« Message size (1953658213) ») à chaque entrée en jeu.
/// </summary>
public sealed class ChatTramasTests
{
    [Fact]
    public void La_reponse_d_entree_annonce_sa_vraie_longueur()
    {
        byte[] trama = ChatServer.RespuestaEntrada();
        Assert.Equal(21, trama.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 21, 0 }, trama[..5]);
        Assert.Equal("{\"success\":true}", Encoding.UTF8.GetString(trama, 5, 16));
    }

    [Fact]
    public void Le_client_relit_exactement_la_reponse_sans_rien_laisser()
    {
        // Même lecture que le client (FrameDelimiter, messageSizeIncludesItself = vrai).
        var pendiente = new List<byte>(ChatServer.RespuestaEntrada());
        var tramas = ChatServer.SacarTramas(pendiente);
        Assert.Single(tramas);
        Assert.Equal(ChatServer.TipoTrama.Aplicacion, tramas[0].Tipo);
        Assert.Empty(pendiente);
    }

    [Fact]
    public void Une_trame_coupee_en_deux_morceaux_attend_la_suite()
    {
        byte[] entree = ChatServer.Trama(ChatServer.TipoTrama.Aplicacion, Encoding.UTF8.GetBytes("{\"token\":\"x\"}"));
        byte[] ping = ChatServer.Trama(ChatServer.TipoTrama.Ping, new byte[16]);
        var flux = entree.Concat(ping).ToArray();

        var pendiente = new List<byte>(flux[..7]);
        Assert.Empty(ChatServer.SacarTramas(pendiente));
        pendiente.AddRange(flux[7..]);
        var tramas = ChatServer.SacarTramas(pendiente);
        Assert.Equal(2, tramas.Count);
        Assert.Equal(ChatServer.TipoTrama.Ping, tramas[1].Tipo);
        Assert.Empty(pendiente);
    }

    [Fact]
    public void Entree_puis_ping_recoivent_succes_puis_pong_identique()
    {
        bool entre = false;
        byte[]? r1 = ChatServer.Responder(ChatServer.TipoTrama.Aplicacion, Encoding.UTF8.GetBytes("{\"token\":\"x\"}"), ref entre);
        Assert.True(entre);
        Assert.Equal(ChatServer.RespuestaEntrada(), r1);

        byte[] charge = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        byte[]? r2 = ChatServer.Responder(ChatServer.TipoTrama.Ping, charge, ref entre);
        Assert.Equal(ChatServer.Trama(ChatServer.TipoTrama.Pong, charge), r2);

        Assert.Null(ChatServer.Responder(ChatServer.TipoTrama.Latido, Array.Empty<byte>(), ref entre));
    }

    [Fact]
    public void Rien_n_est_accepte_avant_l_entree()
    {
        bool entre = false;
        Assert.Null(ChatServer.Responder(ChatServer.TipoTrama.Ping, new byte[16], ref entre));
        Assert.False(entre);
    }

    [Fact]
    public void Une_longueur_impossible_coupe_la_connexion()
    {
        // L'ancien bug vu de l'autre côté : « true » lu comme une longueur.
        var pendiente = new List<byte>(Encoding.ASCII.GetBytes("true}"));
        Assert.Throws<InvalidDataException>(() => ChatServer.SacarTramas(pendiente));
    }
}
