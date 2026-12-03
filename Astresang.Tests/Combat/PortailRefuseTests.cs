using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat;

/// <summary>
/// Un sort qui pose un portail sur une case où il ne peut pas aller est refusé ; le serveur dit
/// maintenant pourquoi dans son journal (étape D1b-233 : Errance visée sous un combattant ne laissait
/// aucune ligne et le rapport du bot ne disait rien).
/// </summary>
[Collection("Réglages du serveur")]
public sealed class PortailRefuseTests
{
    private static int Case(int x, int y = 0) => MapGeometry.PointToCell(x, y);

    private static (FightInstance Combat, Fighter Lanceur, Fighter Cible) Combat()
    {
        var combat = new FightInstance(233007, 1) { Dado = new DadoDeCombate(233) };
        var lanceur = new Fighter { Id = 1, CellId = Case(20), Level = 200, MaxHP = 3000, CurrentHP = 3000 };
        var cible = new Fighter { Id = 2, CellId = Case(26), MaxHP = 3000, CurrentHP = 3000 };
        combat.AddPlayer(lanceur);
        combat.AddOpponent(cible);
        combat.StartFight();
        return (combat, lanceur, cible);
    }

    [Fact]
    public void Une_case_libre_peut_recevoir_un_portail()
    {
        var (combat, _, _) = Combat();
        Assert.Null(Portails.PourquoiPasDePortail(combat, Case(23), sousCombattant: false));
        Assert.True(Portails.PeutPoser(combat, Case(23), sousCombattant: false));
    }

    [Fact]
    public void Sous_un_combattant_la_raison_est_dite()
    {
        var (combat, _, cible) = Combat();
        Assert.Equal("est occupée par un combattant",
                     Portails.PourquoiPasDePortail(combat, cible.CellId, sousCombattant: false));
        Assert.Null(Portails.PourquoiPasDePortail(combat, cible.CellId, sousCombattant: true));
    }

    [Fact]
    public void Sur_un_portail_la_raison_est_dite()
    {
        var (combat, lanceur, _) = Combat();
        var pose = new SpellEffect { EffectId = EffectSupport.PlacePortal, DiceNum = 2, Value = 5, Duration = -1 };
        Assert.NotNull(Portails.Poser(combat, lanceur, 14574, 1, pose, Case(23), sousCombattant: false).Pose);

        Assert.Equal("porte déjà un portail", Portails.PourquoiPasDePortail(combat, Case(23), sousCombattant: false));
        Assert.False(Portails.PeutPoser(combat, Case(23), sousCombattant: false));
    }
}
