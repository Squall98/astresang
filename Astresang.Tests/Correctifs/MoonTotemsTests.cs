using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-236 : Moon 7802 (donjon 159). Darkli Moon invoque les quatre totems par des 2960 sur cases fixes
/// (zone « ; ») ; le moteur ne regardait que la case visée par le parent, occupée par Darkli.
/// Étude essais\mecaniques-boss\famille-2-recents.md, combat 2123.
/// </summary>
[Collection("MapManager")]
public sealed class MoonTotemsTests
{
    private const int DarkliMoon = 7803;
    private const int InvocationDesTotems = 28952;

    private static Fighter Joueur(long id, int cellule) => new()
    {
        Id = id, TeamId = 0, CellId = cellule, MaxHP = 100000, CurrentHP = 100000, Level = 200,
        MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
    };

    private static Fighter Monstre(long id, int modele, int cellule) => new()
    {
        Id = id, TeamId = 1, CellId = cellule, MaxHP = 20000, CurrentHP = 20000, Level = 200,
        IsMonster = true, MonsterId = modele, MaxAP = 12, CurrentAP = 12, MaxMP = 5, CurrentMP = 5,
    };

    /// <summary>
    /// Moon : Darkli lance 28952 sur lui-même ; ses quatre 2960 sur cases fixes (zone « ; ») posent
    /// chacun un totem sur sa case (430, 439, 338, 226). Avant, la case visée (celle de Darkli)
    /// était occupée et aucun totem n'apparaissait.
    /// </summary>
    [Fact]
    public void Darkli_invoque_les_quatre_totems_sur_leurs_cases_fixes()
    {
        var combat = new FightInstance(1, 1);
        var darkli = Monstre(-2, DarkliMoon, 300);
        var joueur = Joueur(10, 100);
        combat.AddMonster(darkli); combat.AddPlayer(joueur);

        var issues = EffectEngine.Resolver(combat, darkli, InvocationDesTotems, 1, darkli, EffectEngine.AlLanzar,
                                           combat.RoundNumber, celdaApuntada: darkli.CellId);

        var totems = issues.Where(o => o.Invoca != 0)
                           .Select(o => (o.Invoca, o.CasillaDeLaInvocacion))
                           .OrderBy(t => t.Invoca).ToList();
        Assert.Equal(new[] { (7804, 430), (7805, 439), (7806, 338), (7807, 226) }, totems);
    }

    /// <summary>Une case fixe déjà prise ne reçoit pas de totem ; les autres cases libres, si.</summary>
    [Fact]
    public void Une_case_fixe_occupee_n_invoque_pas_son_totem()
    {
        var combat = new FightInstance(1, 1);
        var darkli = Monstre(-2, DarkliMoon, 300);
        var joueur = Joueur(10, 430);
        combat.AddMonster(darkli); combat.AddPlayer(joueur);

        var issues = EffectEngine.Resolver(combat, darkli, InvocationDesTotems, 1, darkli, EffectEngine.AlLanzar,
                                           combat.RoundNumber, celdaApuntada: darkli.CellId);

        var invoques = issues.Where(o => o.Invoca != 0).Select(o => (o.Invoca, o.CasillaDeLaInvocacion)).ToList();
        Assert.Contains((7805, 439), invoques);
        Assert.Contains((7806, 338), invoques);
        Assert.Contains((7807, 226), invoques);
        Assert.DoesNotContain(invoques, t => t.CasillaDeLaInvocacion == 430);
    }
}
