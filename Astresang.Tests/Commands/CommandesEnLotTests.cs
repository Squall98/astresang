using System.Net;
using System.Net.Sockets;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Commands;

/// <summary>
/// Étape D1b-208, suggestion n° 8 : plusieurs commandes du staff d'un coup, collées sur plusieurs
/// lignes ou séparées par le séparateur réglable (« ;; » au départ). Chaque morceau passe par la
/// même porte qu'une commande seule (droits, journal du staff).
/// </summary>
/// <remarks>La commande .lot d'essai passe au catalogue partagé que lit CatalogueCommandesTests : même collection (D1b-270w).</remarks>
[Collection("Réglages du serveur")]
public sealed class CommandesEnLotTests
{
    private static async Task<(bool Avale, List<string> Recus)> Envoyer(Func<string, string> texte)
    {
        string nom = ".lot" + Random.Shared.Next(10000, 99999);
        var recus = new List<string>();
        var c = new CommandeDeclaree(new CommandeCatalogue(nom, nom, [], CommandHandler.CategorieEssais, nom, "Essai.", false, ""), null,
            ctx => { lock (recus) recus.Add(ctx.Arguments); return Task.CompletedTask; });
        RegistreCommandesJeu.Inscrire(c);
        var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
            using var serveur = await ecoute.AcceptTcpClientAsync();
            var session = GameSession.SinSocket();
            session.BindAccount(4244, 1);
            using (SessionContext.Push(session))
                return (await CommandHandler.TryHandleAsync(serveur.GetStream(), texte(nom), 0, 4244), recus);
        }
        finally
        {
            ecoute.Stop();
            RegistreCommandesJeu.Retirer(c);
        }
    }

    [Fact]
    public async Task Plusieurs_lignes_collees_passent_chacune_dans_l_ordre()
    {
        var (avale, recus) = await Envoyer(n => $"{n} un\r\n{n} deux\n{n} trois");
        Assert.True(avale);
        Assert.Equal(new[] { "un", "deux", "trois" }, recus);
    }

    [Fact]
    public async Task Le_separateur_enchaine_sur_une_seule_ligne()
    {
        var (avale, recus) = await Envoyer(n => $"{n} un ;; {n} deux");
        Assert.True(avale);
        Assert.Equal(new[] { "un", "deux" }, recus);
    }

    [Fact]
    public async Task Un_morceau_qui_n_est_pas_une_commande_laisse_la_ligne_entiere()
    {
        var (avale, recus) = await Envoyer(n => $"{n} un ;; bonjour");
        Assert.True(avale);
        Assert.Equal(new[] { "un ;; bonjour" }, recus);
    }

    [Fact]
    public async Task Au_dela_du_plafond_rien_ne_part()
    {
        var (avale, recus) = await Envoyer(n => string.Join("\n", Enumerable.Range(1, 21).Select(i => $"{n} {i}")));
        Assert.True(avale);
        Assert.Empty(recus);
    }
}
