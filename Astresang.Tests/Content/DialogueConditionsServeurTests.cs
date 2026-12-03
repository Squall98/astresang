using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Content;

public sealed class DialogueConditionsServeurTests
{
    [Fact]
    public async Task Sans_journal_les_conditions_sont_encore_appliquees()
    {
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var session = new GameSession(serveur.GetStream());
        using var contexte = SessionContext.Push(session);
        var ligne = new DialogueLine
        {
            Message = 100,
            Choices = new DialogueChoice[]
            {
                new() { Reply = 1 },
                new() { Reply = 2, Quest = 55 },
                new() { Reply = 3, Quest = 55, AfterQuest = true },
                new() { Reply = 4, AfterElement = 99 },
            },
        };

        Assert.Null(session.State.Quests);
        Assert.Equal(new long[] { 1 }, NpcHandler.LasQueTocan(ligne));
        session.State.ElementsUsed.Add(99);
        Assert.Equal(new long[] { 1, 4 }, NpcHandler.LasQueTocan(ligne));
    }

    [Fact]
    public async Task Une_phrase_ecrite_ne_reintroduit_pas_une_reponse_masquee()
    {
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var session = new GameSession(serveur.GetStream());
        using var contexte = SessionContext.Push(session);
        var modele = new Npcs.Template { Replies = new long[] { 2 } };
        var ligne = new DialogueLine
        {
            Message = 100,
            Choices = new[] { new DialogueChoice { Reply = 2, Quest = 55 } },
        };

        await NpcHandler.PreguntarAsync(serveur.GetStream(), ligne.Message, System.Array.Empty<long>(), modele, ligne);

        Assert.Empty(session.State.ReponsesDialogue);
    }
}
