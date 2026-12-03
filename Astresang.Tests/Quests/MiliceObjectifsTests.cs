using System.Net;
using System.Net.Sockets;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Alignements;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using GestionQuetes = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests;

/// <summary>
/// Relecture D1b-197 (H2) : le dialogue d'un recruteur de milice (recrutement ou refus) partait
/// avant la validation des objectifs « parler à ». La quête 1424 demande de parler aux deux
/// recruteurs : ses deux objectifs doivent se cocher quel que soit le camp du personnage.
/// </summary>
[Collection("MapManager")]
public sealed class MiliceObjectifsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Parler_aux_deux_recruteurs_coche_les_objectifs_de_la_quete_1424(int camp)
    {
        const int quete = 1424;
        Npcs.Initialize();
        GestionQuetes.Load();
        var donnees = Assert.IsType<DonneesAlignement>(ServiceAlignement.Donnees);
        var etape = GestionQuetes.Book!.Of(quete)!.Steps
            .First(s => donnees.Milices.All(m => s.Objectives.Any(o => o.NpcId == m.Pnj)));

        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        var session = new GameSession(flux);
        session.State.CharacterLevel = 50;
        session.State.Quests = new QuestLog(GestionQuetes.Book!, () => 50, () => session.State.MapId);
        if (camp != 0) session.State.Alignement = new EtatAlignement(camp);
        using var contexte = SessionContext.Push(session);
        var journal = session.State.Quests!;
        journal.Restore(quete, etape.Id, "", false);

        foreach (var milice in donnees.Milices)
        {
            session.State.MapId = milice.Carte;
            var pose = Assert.Single(Npcs.OnMap(milice.Carte), s => s.NpcId == milice.Pnj);
            await NpcHandler.InteractAsync(flux, ConnectionProtocol.Push(Op.Iov,
                Pb.New().Var(1, Npcs.Talk).Var(2, milice.Carte).Var(3, pose.ContextualId).Build()));
            var objectif = etape.Objectives.First(o => o.NpcId == milice.Pnj);
            var run = journal.Run(quete)!;
            Assert.True(run.StepId != etape.Id || run.Finished || run.Done.Contains(objectif.Id),
                $"Objectif {objectif.Id} (PNJ {milice.Pnj}) non coché pour le camp {camp}.");
        }
        // L'étape 2044 compte d'autres PNJ à voir : seuls les deux recruteurs sont cochés ici.
        Assert.All(donnees.Milices, m => Assert.True(journal.ObjectiveDone(etape.Objectives.First(o => o.NpcId == m.Pnj).Id)));
    }
}
