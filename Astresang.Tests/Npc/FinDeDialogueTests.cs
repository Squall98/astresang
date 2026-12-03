using System.Net;
using System.Net.Sockets;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Expeditions;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Npc;

/// <summary>
/// Étape D1b-205 : une fenêtre de dialogue de PNJ ne doit jamais rester sans sortie. Le jeu ne la ferme
/// qu'au kld de raison 1 ; le kld 10 (celui du zaap) le laisse à l'écran.
/// </summary>
[Collection("MapManager")]
public sealed class FinDeDialogueTests
{
    [Fact]
    public async Task La_croix_sans_rien_d_ouvert_cote_serveur_ferme_aussi_une_fenetre_de_PNJ()
    {
        var (session, flux, client) = await Preparer();
        using var contexte = SessionContext.Push(session);

        await NpcHandler.FermerCroixSansRienAsync(flux);

        Assert.Equal(ConnectionProtocol.NpcDialogCloseReason, await LireKld(client.GetStream()));
    }

    [Fact]
    public async Task Une_reponse_qu_Homer_n_a_pas_affichee_ferme_la_fenetre()
    {
        var (session, flux, client) = await Preparer();
        using var contexte = SessionContext.Push(session);
        session.State.OpenDialogueNpcId = CatalogueExpeditions.Actuel.Homer;
        session.State.OpenDialogueMapId = session.State.MapId;
        session.State.ReponsesDialogue = System.Array.Empty<long>();

        await NpcHandler.ReplyAsync(flux, ConnectionProtocol.Push(Op.Ioy, Pb.New().Var(1, 123456).Build()));

        Assert.Equal(ConnectionProtocol.NpcDialogCloseReason, await LireKld(client.GetStream()));
        Assert.False(NpcHandler.IsDialogueOpen);
    }

    private static async Task<(GameSession, NetworkStream, TcpClient)> Preparer()
    {
        var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        var serveur = await ecoute.AcceptTcpClientAsync();
        ecoute.Stop();
        var flux = serveur.GetStream();
        var session = new GameSession(flux);
        session.State.MapId = 99093249;
        session.State.CharacterId = 1;
        session.State.CharacterLevel = 30;
        return (session, flux, client);
    }

    private static async Task<long> LireKld(NetworkStream flux)
    {
        using var delai = new CancellationTokenSource(System.TimeSpan.FromSeconds(3));
        while (true)
        {
            byte[] trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux).WaitAsync(delai.Token);
            if (ConnectionProtocol.ReadPayload(trame, Op.Kld) is not { } kld) continue;
            return ProtoMessage.Parse(kld).Fields.First(f => f.FieldNumber == 1).VarIntValue;
        }
    }
}
