using System.Net;
using System.Net.Sockets;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using GestionQuetes = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests;

[Collection("MapManager")]
public sealed class OffresDialogueTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task La_phrase_partagee_ne_demarre_que_l_offre_affichee(bool changeDeCarte, bool mauvaiseReponse)
    {
        const long carte = 166855168;
        const int pnj = 1230, offerte = 2484, autre = 494;
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        var session = Session(flux, carte, 50);
        using var contexte = SessionContext.Push(session);
        var journal = session.State.Quests!;
        Assert.True(journal.CanStart(offerte, out _));
        Assert.True(journal.CanStart(autre, out _));

        await Ouvrir(flux, pnj, carte);
        Assert.Equal(7597, session.State.OpenDialogueMessage);
        if (changeDeCarte) session.State.MapId++;
        long reponse = mauvaiseReponse ? 1 : Npcs.TemplateOf(pnj)!.Replies[^1];
        await Repondre(flux, reponse);

        Assert.Null(journal.Run(autre));
        Assert.Equal(!changeDeCarte && !mauvaiseReponse, journal.Run(offerte) != null);
    }

    /// <summary>
    /// D1b-196 : depuis V293, 272, 273 et 274 ne se prenaient plus chez le PNJ 6401 (elles partaient de la phrase 4446,
    /// l'offre de la 271). Chacune, seule prenable (les trois autres finies), est offerte et démarre.
    /// </summary>
    [Theory]
    [InlineData(271)]
    [InlineData(272)]
    [InlineData(273)]
    [InlineData(274)]
    public async Task Les_quetes_271_a_274_se_prennent_chez_le_pnj_6401(int quete)
    {
        const long carte = 216530944;
        const int pnj = 6401;
        int[] serie = [271, 272, 273, 274];
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        var session = Session(flux, carte, 200);
        using var contexte = SessionContext.Push(session);
        var journal = session.State.Quests!;
        // Un personnage de Brâkmar (Ps=2, Pa=54) : le PNJ 6401 n'ouvre pas son menu de recrutement. 271 demande la 270 finie.
        session.State.Alignement = new Astresang.Server.Ajouts.Alignements.EtatAlignement(2, Niveau: 54);
        // Seule la quête visée reste à prendre : toutes les autres quêtes du PNJ ici (271 à 274, celles du camp…) sont finies.
        var autres = GestionQuetes.QuestsGivenBy(pnj, carte).Append(270).Where(q => q != quete).Distinct().ToList();
        Assert.All(serie.Where(q => q != quete), q => Assert.Contains(q, autres));
        foreach (int autre in autres)
        {
            var etapes = GestionQuetes.Book!.Of(autre)!.Steps;
            journal.Restore(autre, etapes[^1].Id, "", true);
        }
        Assert.True(journal.CanStart(quete, out var pourquoi), pourquoi.ToString());
        Assert.Contains(quete, GestionQuetes.QuestsGivenBy(pnj, carte));
        Assert.Equal(4446, GestionQuetes.PhraseQuiLaDonne(GestionQuetes.Book!.Of(quete)!, Npcs.TemplateOf(pnj), Astresang.Server.Managers.NpcDialogues.For(pnj, carte)));

        await Ouvrir(flux, pnj, carte);
        var offre = Assert.IsType<GestionQuetes.OffreDialogue>(session.State.OffreDialogue);
        Assert.Equal(quete, offre.Quete);
        var reponses = await LireReponses(client.GetStream());
        await Repondre(flux, reponses[^1]);
        Assert.NotNull(journal.Run(quete));
    }

    [Fact]
    public async Task Les_deux_offres_de_la_phrase_9035_se_prennent_en_deux_dialogues()
    {
        const long carte = 76285958;
        const int pnj = 1467, prerequis = 741;
        int[] quetes = [731, 924];
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        var session = Session(flux, carte, 200);
        using var contexte = SessionContext.Push(session);
        var journal = session.State.Quests!;
        journal.Restore(prerequis, GestionQuetes.Book!.Of(prerequis)!.Steps[0].Id, "", true);
        Assert.All(quetes, q => Assert.True(journal.CanStart(q, out _)));

        for (int dejaDemarrees = 0; dejaDemarrees < quetes.Length; dejaDemarrees++)
        {
            await Ouvrir(flux, pnj, carte);
            Assert.Equal(9035, session.State.OpenDialogueMessage);
            var offre = Assert.IsType<GestionQuetes.OffreDialogue>(session.State.OffreDialogue);
            Assert.Contains(offre.Quete, quetes);
            Assert.Null(journal.Run(offre.Quete));
            var reponses = await LireReponses(client.GetStream());
            await Repondre(flux, reponses[^1]);
            Assert.NotNull(journal.Run(offre.Quete));
            Assert.Equal(dejaDemarrees + 1, quetes.Count(q => journal.Run(q) != null));
        }
    }

    [Fact]
    public async Task Le_retour_ecrit_reste_affiche_quand_la_quete_a_une_branche()
    {
        const long carte = 200804356;
        const int pnj = 5130, prerequis = 2099, quete = 2120;
        const long racine = 38840, retour = 50989, phrase = 39165;
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        var session = Session(flux, carte, 200);
        using var contexte = SessionContext.Push(session);
        var journal = session.State.Quests!;

        await Ouvrir(flux, pnj, carte);
        Assert.Equal((racine, retour), (session.State.OpenDialogueMessage, Assert.Single(await LireReponses(client.GetStream()))));
        journal.Restore(prerequis, GestionQuetes.Book!.Of(prerequis)!.Steps[0].Id, "", true);
        Assert.True(journal.CanStart(quete, out _));

        await Ouvrir(flux, pnj, carte);
        Assert.Equal(racine, session.State.OpenDialogueMessage);
        Assert.True(NpcDialogues.For(pnj, carte)!.First()!.Choice(retour)!.ReturnsHome);
        var reponses = await LireReponses(client.GetStream());
        Assert.Contains(retour, reponses);
        long branche = Assert.Single(reponses, r => r != retour);
        await Repondre(flux, branche);
        Assert.Equal(phrase, session.State.OpenDialogueMessage);
        Assert.Null(journal.Run(quete));
        long acceptation = Assert.Single(await LireReponses(client.GetStream()));
        Assert.NotEqual(branche, acceptation);
        await Repondre(flux, acceptation);
        Assert.NotNull(journal.Run(quete));
    }

    /// <summary>
    /// D1b-235 (lot 14) : l'offre ouverte par une réplique libre du modèle ne prend jamais une réplique de l'arbre écrit,
    /// même plus bas que la racine. Chez Franklin Gon (1607), la 68465 donne la 2461 deux phrases plus bas (51067) ; prise
    /// pour ouvrir l'offre, elle montrait l'offre au lieu de donner la quête (lot 13 : « la réponse 68465 ne fait rien »).
    /// </summary>
    [Fact]
    public async Task L_offre_ne_reprend_aucune_reponse_de_l_arbre_ecrit()
    {
        const long carte = 76284416;
        const int pnj = 1607, clan = 934, quete = 2461;
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var flux = serveur.GetStream();
        var session = Session(flux, carte, 200);
        using var contexte = SessionContext.Push(session);
        var journal = session.State.Quests!;
        journal.Restore(clan, GestionQuetes.Book!.Of(clan)!.Steps[^1].Id, "", true);
        var arbre = NpcDialogues.For(pnj, carte)!;
        Assert.Equal(quete, arbre.Line(51067)!.Choice(68465)!.StartsQuest);

        await Ouvrir(flux, pnj, carte);
        var (ouvrir, accepter) = session.State.BrancheQuete;
        Assert.All(new[] { ouvrir, accepter }.Where(r => r != 0),
                   r => Assert.All(arbre.Lines, l => Assert.Null(l.Choice(r))));
    }

    private static async Task<long[]> LireReponses(NetworkStream flux)
    {
        using var delai = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            byte[] trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux).WaitAsync(delai.Token);
            if (ConnectionProtocol.ReadPayload(trame, Op.Ios) is not { } question) continue;
            return ProtoMessage.Parse(question).Fields.Where(f => f.FieldNumber == 2)
                .Select(f => Assert.Single(ProtoMessage.Parse(f.BytesValue).Fields, g => g.FieldNumber == 1).VarIntValue).ToArray();
        }
    }

    private static GameSession Session(NetworkStream flux, long carte, int niveau)
    {
        Npcs.Initialize();
        GestionQuetes.Load();
        var session = new GameSession(flux);
        session.State.MapId = carte;
        session.State.CharacterLevel = niveau;
        session.State.Quests = new QuestLog(GestionQuetes.Book!, () => niveau, () => 0);
        return session;
    }

    private static Task Ouvrir(NetworkStream flux, int pnj, long carte)
    {
        var pose = Assert.Single(Npcs.OnMap(carte), s => s.NpcId == pnj);
        return NpcHandler.InteractAsync(flux, ConnectionProtocol.Push(Op.Iov,
            Pb.New().Var(1, Npcs.Talk).Var(2, carte).Var(3, pose.ContextualId).Build()));
    }

    private static Task Repondre(NetworkStream flux, long reponse)
        => NpcHandler.ReplyAsync(flux, ConnectionProtocol.Push(Op.Ioy, Pb.New().Var(1, reponse).Build()));
}
