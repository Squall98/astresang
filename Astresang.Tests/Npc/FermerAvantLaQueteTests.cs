using System.Net;
using System.Net.Sockets;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using GestionQuetes = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Npc;

/// <summary>
/// Étape D1b-208, défaut n° 10 (reste) : une réponse qui démarre une quête et ne mène plus à rien
/// ferme le dialogue AVANT la quête. Avant, ief, idu et iom partaient avant le kld (quête 55,
/// Amayiro) et le jeu gardait sa fenêtre.
/// </summary>
[Collection("MapManager")]
public sealed class FermerAvantLaQueteTests
{
    [Fact]
    public async Task Le_kld_part_avant_la_quete_et_une_seule_fois()
    {
        const long carte = 166855168;
        const int pnj = 1230, offerte = 2484;
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        Npcs.Initialize();
        GestionQuetes.Load();
        var session = new GameSession(flux);
        session.State.MapId = carte;
        session.State.CharacterLevel = 50;
        session.State.Quests = new QuestLog(GestionQuetes.Book!, () => 50, () => 0);
        using var contexte = SessionContext.Push(session);

        var pose = Assert.Single(Npcs.OnMap(carte), s => s.NpcId == pnj);
        await NpcHandler.InteractAsync(flux, ConnectionProtocol.Push(Op.Iov,
            Pb.New().Var(1, Npcs.Talk).Var(2, carte).Var(3, pose.ContextualId).Build()));
        await Lire(client);

        await NpcHandler.ReplyAsync(flux, ConnectionProtocol.Push(Op.Ioy,
            Pb.New().Var(1, Npcs.TemplateOf(pnj)!.Replies[^1]).Build()));
        var apres = await Lire(client);

        Assert.NotNull(session.State.Quests!.Run(offerte));
        int kld = apres.IndexOf(Op.Kld);
        int quete = apres.FindIndex(o => o is Op.Ief or Op.Idu or Op.Iom);
        Assert.True(quete >= 0, string.Join(",", apres));
        Assert.True(kld >= 0 && kld < quete, string.Join(",", apres));
        Assert.Single(apres, o => o == Op.Kld);
    }

    private static readonly string[] Suivis = { Op.Kld, Op.Ief, Op.Idu, Op.Iom };

    private static async Task<List<string>> Lire(TcpClient client)
    {
        var vus = new List<string>();
        var flux = client.GetStream();
        await Task.Delay(150);
        while (client.Available > 0)
        {
            byte[] trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux);
            vus.Add(Suivis.FirstOrDefault(op => ConnectionProtocol.ReadPayload(trame, op) != null) ?? "?");
            if (client.Available == 0) await Task.Delay(50);
        }
        return vus;
    }
}

/// <summary>
/// Étape D1b-208, défaut n° 10 (reste, Klasmor) : une réponse qui téléporte ferme bien le dialogue
/// avant la carte, mais le jeu garde sa fenêtre. Filet : après l'autre carte, le kld est renvoyé.
/// </summary>
[Collection("MapManager")]
public sealed class FinDeDialogueApresLaCarteTests
{
    [Fact]
    public async Task Un_dialogue_ferme_juste_avant_une_autre_carte_est_referme_apres()
    {
        var (session, flux, client) = await Preparer();
        using (SessionContext.Push(session)) await NpcHandler.CloseAsync(flux);
        await Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.SurCarteAfficheeAsync(session, 99093249);
        Assert.Single(await Lire(client), o => o == Op.Kld);

        await Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.SurCarteAfficheeAsync(session, 153880835);
        Assert.Single(await Lire(client), o => o == Op.Kld);

        // Une seule fois par fermeture : la carte d'après ne renvoie plus rien.
        await Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.SurCarteAfficheeAsync(session, 99093249);
        Assert.DoesNotContain(Op.Kld, await Lire(client));
    }

    [Fact]
    public async Task Un_dialogue_ferme_il_y_a_longtemps_n_est_pas_referme()
    {
        var t0 = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);
        Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.Horloge = () => t0;
        try
        {
            var (session, flux, client) = await Preparer();
            using (SessionContext.Push(session)) await NpcHandler.CloseAsync(flux);
            await Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.SurCarteAfficheeAsync(session, 99093249);
            await Lire(client);
            Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.Horloge = () => t0.AddSeconds(60);
            await Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.SurCarteAfficheeAsync(session, 153880835);
            Assert.DoesNotContain(Op.Kld, await Lire(client));

            // Un dialogue resté ouvert côté serveur sur l'ancienne carte se ferme, lui, toujours.
            session.State.OpenDialogueNpcId = 4398;
            session.State.OpenDialogueMapId = 153880835;
            await Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.SurCarteAfficheeAsync(session, 99093249);
            Assert.Single(await Lire(client), o => o == Op.Kld);
            Assert.Equal(0, session.State.OpenDialogueNpcId);
        }
        finally { Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.Horloge = null; }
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

    internal static async Task<List<string>> Lire(TcpClient client)
    {
        var vus = new List<string>();
        var flux = client.GetStream();
        await Task.Delay(150);
        while (client.Available > 0)
        {
            byte[] trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux);
            vus.Add(ConnectionProtocol.ReadPayload(trame, Op.Kld) != null ? Op.Kld : "?");
            if (client.Available == 0) await Task.Delay(50);
        }
        return vus;
    }
}
