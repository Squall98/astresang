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
/// Étape D1b-203 (vérifications finales, geste 7) : après le recrutement, Amayiro offrait la quête 55
/// sur la phrase 921, la phrase de sa première étape, qu'aucun PNJ du client ne dit. Le jeu ne sait
/// afficher que les phrases et les réponses du PNJ (<c>dialogMessages</c>, <c>dialogReplies</c>) : la
/// fenêtre restait cachée et bloquait ensuite tous les PNJ jusqu'à « Changer de personnage ».
/// Toute question envoyée par un recruteur de milice doit être une phrase qu'il dit, avec ses réponses.
/// </summary>
[Collection("MapManager")]
public sealed class QueteDuCampVisibleTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Le_recruteur_offre_la_quete_du_camp_sur_une_phrase_que_le_jeu_sait_afficher(int camp)
    {
        var (session, flux, client, milice) = await Preparer(camp);
        using var contexte = SessionContext.Push(session);
        var modele = Npcs.TemplateOf(milice.Pnj)!;

        var pose = Assert.Single(Npcs.OnMap(milice.Carte), s => s.NpcId == milice.Pnj);
        await NpcHandler.InteractAsync(flux, ConnectionProtocol.Push(Op.Iov,
            Pb.New().Var(1, Npcs.Talk).Var(2, milice.Carte).Var(3, pose.ContextualId).Build()));

        var offre = Assert.IsType<GestionQuetes.OffreDialogue>(session.State.OffreDialogue);
        var (phrase, reponses) = await LireQuestion(client.GetStream());
        Assert.True(modele.Says(phrase), $"Phrase {phrase} inconnue du PNJ {milice.Pnj} : le jeu ne l'affiche pas.");
        Assert.NotEmpty(reponses);
        Assert.All(reponses, r => Assert.Contains(r, modele.Replies));

        await NpcHandler.ReplyAsync(flux, ConnectionProtocol.Push(Op.Ioy, Pb.New().Var(1, reponses[^1]).Build()));
        Assert.NotNull(session.State.Quests!.Run(offre.Quete));
    }

    [Fact]
    public async Task Demander_sa_premiere_mission_apres_le_recrutement_ouvre_la_quete_du_camp()
    {
        var (session, flux, client, milice) = await Preparer(1);
        using var contexte = SessionContext.Push(session);
        var modele = Npcs.TemplateOf(milice.Pnj)!;
        // Juste après « je fais de toi un milicien » : la phrase Recrute et sa seule réponse, Continuer.
        session.State.OpenDialogueNpcId = milice.Pnj;
        session.State.OpenDialogueMapId = milice.Carte;
        session.State.OpenDialogueMessage = milice.Recrute;
        session.State.ReponsesDialogue = new[] { milice.Continuer };

        await NpcHandler.ReplyAsync(flux, ConnectionProtocol.Push(Op.Ioy, Pb.New().Var(1, milice.Continuer).Build()));

        var offre = Assert.IsType<GestionQuetes.OffreDialogue>(session.State.OffreDialogue);
        var (phrase, reponses) = await LireQuestion(client.GetStream());
        Assert.True(modele.Says(phrase), $"Phrase {phrase} inconnue du PNJ {milice.Pnj}.");
        Assert.All(reponses, r => Assert.Contains(r, modele.Replies));
        await NpcHandler.ReplyAsync(flux, ConnectionProtocol.Push(Op.Ioy, Pb.New().Var(1, reponses[^1]).Build()));
        Assert.NotNull(session.State.Quests!.Run(offre.Quete));
    }

    private static async Task<(GameSession, NetworkStream, TcpClient, DonneesAlignement.Milice)> Preparer(int camp)
    {
        Npcs.Initialize();
        GestionQuetes.Load();
        var donnees = Assert.IsType<DonneesAlignement>(ServiceAlignement.Donnees);
        var milice = Assert.IsType<DonneesAlignement.Milice>(donnees.DuCamp(camp));
        var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        var serveur = await ecoute.AcceptTcpClientAsync();
        ecoute.Stop();
        var flux = serveur.GetStream();
        var session = new GameSession(flux);
        session.State.MapId = milice.Carte;
        session.State.CharacterLevel = 50;
        session.State.Quests = new QuestLog(GestionQuetes.Book!, () => 50, () => milice.Carte);
        session.State.Alignement = new EtatAlignement(camp);
        return (session, flux, client, milice);
    }

    private static async Task<(long Phrase, long[] Reponses)> LireQuestion(NetworkStream flux)
    {
        using var delai = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            byte[] trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux).WaitAsync(delai.Token);
            if (ConnectionProtocol.ReadPayload(trame, Op.Ios) is not { } question) continue;
            var champs = ProtoMessage.Parse(question).Fields;
            long phrase = champs.First(f => f.FieldNumber == 1).VarIntValue;
            long[] reponses = champs.Where(f => f.FieldNumber == 2)
                .Select(f => Assert.Single(ProtoMessage.Parse(f.BytesValue).Fields, g => g.FieldNumber == 1).VarIntValue).ToArray();
            return (phrase, reponses);
        }
    }
}
