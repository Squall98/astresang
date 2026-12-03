using System.Reflection;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Relecture;

[Collection("Réglages du serveur")]
public class DeclencheursJ03RelectureTests
{
    private const int SortSousCds = 15528;
    private const int EtatSousCds = 1651;

    [Theory]
    [InlineData(5000)]
    [InlineData(1)]
    public async Task Un_sort_qui_blesse_declenche_CDS_meme_sur_un_coup_fatal(int vieDeLaCible)
    {
        var (combat, porteur, cible) = PreparerCombat(vieDeLaCible);
        await ArmerCds(combat, porteur);
        Assert.False(porteur.Buffs.TieneEstado(EtatSousCds));

        await InfligerUnCoupDEau(combat, porteur, cible);

        Assert.True(cible.CurrentHP < vieDeLaCible);
        Assert.Equal(vieDeLaCible > 1, cible.IsAlive);
        Assert.True(porteur.Buffs.TieneEstado(EtatSousCds));
    }

    [Fact]
    public async Task Un_sort_contre_un_invulnerable_ne_declenche_pas_CDS()
    {
        var (combat, porteur, cible) = PreparerCombat(5000);
        cible.Buffs.PonerEstado(56);
        Assert.True(SpellStates.ShieldsFromBlow(cible, MapGeometry.Distance(porteur.CellId, cible.CellId)));
        await ArmerCds(combat, porteur);

        await InfligerUnCoupDEau(combat, porteur, cible);

        Assert.Equal(5000, cible.CurrentHP);
        Assert.False(porteur.Buffs.TieneEstado(EtatSousCds));
    }

    private static (FightInstance Combat, Fighter Porteur, Fighter Cible) PreparerCombat(int vie)
    {
        var combat = new FightInstance(1, 1);
        var porteur = new Fighter { Id = -1, CellId = 300, IsMonster = true, Level = 100, MaxHP = 5000, CurrentHP = 5000 };
        var cible = new Fighter { Id = 10, CellId = 330, Level = 100, MaxHP = vie, CurrentHP = vie };
        combat.AddOpponent(porteur);
        combat.AddPlayer(cible);
        return (combat, porteur, cible);
    }

    private static Task ArmerCds(FightInstance combat, Fighter porteur)
    {
        var methode = typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Task)methode.Invoke(null, new object?[]
        {
            null, combat, porteur, SortSousCds, 1, porteur, porteur.CellId, EffectEngine.AlLanzar,
            SpellEffects.De(SortSousCds, 1), false, -1, false, false,
        })!;
    }

    private static Task InfligerUnCoupDEau(FightInstance combat, Fighter porteur, Fighter cible)
    {
        var degats = new SpellEffect { EffectId = 96, EffectUid = 1, DiceNum = 100, TargetMask = "A", Triggers = "I" };
        return FightHandler.UnGolpeAsync(null, combat, porteur, SortSousCds, degats, 3, cible, 100, 0, false);
    }
}
