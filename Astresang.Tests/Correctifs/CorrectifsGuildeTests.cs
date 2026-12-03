using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Guilde (D1a-44) : le chef qui part (ou qu'on supprime) laisse sa place au plus gradé, et une
/// guilde vide est dissoute. Écrit dans la copie de world.db de l'atelier, avec des persos fictifs.
/// </summary>
[Collection("guild raids")]
public sealed class CorrectifsGuildeTests
{
    [Fact]
    public void Le_chef_ne_quitte_pas_sa_guilde_tant_qu_il_reste_des_membres()
    {
        const long chef = -4420, membre = -4421;
        var guilde = GuildStore.Create(chef, "Essai D1a-44 b " + Guid.NewGuid().ToString("N")[..6], 1, 1, 1, 1);
        try
        {
            GuildStore.Join(membre, guilde.Id);
            Assert.False(GuildHandler.PuedeIrse(chef));
            Assert.True(GuildHandler.PuedeIrse(membre));
            GuildStore.Leave(membre);
            Assert.True(GuildHandler.PuedeIrse(chef));   // seul : partir dissout
        }
        finally
        {
            GuildStore.Leave(membre);
            GuildStore.Leave(chef);
        }
    }

    [Fact]
    public void Le_chef_qui_part_laisse_la_place_puis_la_guilde_vide_disparait()
    {
        const long chef = -4410, ancien = -4411, nouveau = -4412;
        var guilde = GuildStore.Create(chef, "Essai D1a-44 " + Guid.NewGuid().ToString("N")[..6], 1, 1, 1, 1);
        try
        {
            GuildStore.Join(ancien, guilde.Id);
            Thread.Sleep(5);
            GuildStore.Join(nouveau, guilde.Id);

            GuildStore.Leave(chef);
            Assert.Equal(GuildStore.RankLeader, GuildStore.RankOf(ancien));   // le plus ancien, même rang
            Assert.NotEqual(GuildStore.RankLeader, GuildStore.RankOf(nouveau));

            GuildStore.Leave(ancien);
            Assert.Equal(GuildStore.RankLeader, GuildStore.RankOf(nouveau));

            GuildStore.Leave(nouveau);
            Assert.DoesNotContain(GuildStore.AllGuilds(), g => g.Id == guilde.Id);
        }
        finally
        {
            foreach (long p in new[] { chef, ancien, nouveau }) GuildStore.Leave(p);
        }
    }

    [Fact]
    public void Le_successeur_est_le_rang_le_plus_haut_puis_le_plus_ancien()
    {
        var rangs = new List<GuildStore.Rank>
        {
            new() { Id = 1, Order = 0 }, new() { Id = 2, Order = 1 }, new() { Id = 4, Order = 3 },
        };
        var membres = new List<GuildStore.Member>
        {
            new() { CharacterId = 10, Rank = 4, JoinedUtcMs = 1 },
            new() { CharacterId = 11, Rank = 2, JoinedUtcMs = 50 },
            new() { CharacterId = 12, Rank = 2, JoinedUtcMs = 20 },
        };
        Assert.Equal(12, GuildStore.Successor(membres, rangs).CharacterId);
    }

    [Fact]
    public void Supprimer_un_perso_le_sort_de_sa_guilde()
    {
        string code = File.ReadAllText(Path.Combine(Racine(), "Astresang.Server", "Managers", "DatabaseManager.cs"));
        int i = code.IndexOf("public static string DeleteCharacter", StringComparison.Ordinal);
        Assert.Contains("GuildStore.Leave(characterId)", code.Substring(i, 4000));
    }

    private static string Racine()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
        return d!.FullName;
    }
}
