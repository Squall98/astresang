using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>Petits correctifs du combat (D1a-44).</summary>
public sealed class CorrectifsCombatTests
{
    [Fact]
    public void Un_sort_a_0_PA_ne_coute_rien()
    {
        // Grade trouvé (LevelId non nul) et coût 0 : gratuit. Avant, il coûtait 3 PA.
        Assert.Equal(0, FightHandler.CosteAPagar(0, 12345));
        Assert.Equal(4, FightHandler.CosteAPagar(4, 12345));
    }

    [Fact]
    public void Un_sort_inconnu_garde_le_cout_courant()
    {
        Assert.Equal(3, FightHandler.CosteAPagar(0, 0));
    }

    [Fact]
    public void Abandonner_pendant_le_placement_est_accepte()
    {
        var combat = new FightInstance(1, 1);
        var joueur = new Fighter { Id = 7, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100 };
        combat.AddPlayer(joueur);
        combat.AddMonster(new Fighter { Id = -1, TeamId = 1, CellId = 200, MaxHP = 10, CurrentHP = 10, IsMonster = true });

        Assert.Equal(FightState.Placement, combat.State);
        Assert.True(FightHandler.AbandonaEnLaColocacion(combat, 7));
        Assert.False(FightHandler.AbandonaEnLaColocacion(combat, 8));   // pas dans ce combat

        combat.StartFight();
        Assert.False(FightHandler.AbandonaEnLaColocacion(combat, 7));   // en jeu : chemin habituel
    }
}
