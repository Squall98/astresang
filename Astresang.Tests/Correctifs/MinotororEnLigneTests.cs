using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-236 : Minotoror 7925 (donjon 148). Frappé en ligne, son attitude 29651 (1017 sous DBE) doit viser
/// l'attaquant, pour que la croix Q63 du niv. 3 le trouve et lui pose le niv. 4 (1077 : -10 % de résistance).
/// Étude essais\mecaniques-boss\famille-2-recents.md, combat 2173.
/// </summary>
[Collection("MapManager")]
public sealed class MinotororEnLigneTests
{
    private const int Minotoror = 7925;
    private const int Emplafonnage = 29651;   // son sort de départ (attitude)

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
    /// Minotoror : frappé en ligne (DBE), le 1017 de son attitude lance le niv. 2 sur l'ATTAQUANT ;
    /// la croix Q63 autour de l'attaquant le trouve, l'attire et il prend le niv. 4 : 1077 -10 %.
    /// Avant, le niv. 2 partait sur lui-même, la croix sans centre ne le contenait jamais.
    /// </summary>
    [Fact]
    public void Le_Minotoror_frappe_en_ligne_perd_dix_pour_cent_de_resistance()
    {
        var combat = new FightInstance(1, 1);
        var mino = Monstre(-1, Minotoror, 300);
        var (x, y) = MapGeometry.CellToPoint(300);
        var attaquant = Joueur(10, MapGeometry.PointToCell(x + 4, y));   // même ligne, à 4 cases
        combat.AddMonster(mino); combat.AddPlayer(attaquant);

        combat.TriggeringAttacker = attaquant;
        var issues = EffectEngine.Resolver(combat, mino, Emplafonnage, 1, mino, "DBE", combat.RoundNumber,
                                           celdaApuntada: mino.CellId, armar: false);
        combat.TriggeringAttacker = null;

        Assert.Contains(issues, o => o.HechizoOrigen == Emplafonnage && o.NivelOrigen == 4
                                     && o.Efecto.EffectId == 1077 && o.Sobre == mino);
        Assert.NotEqual(300, mino.CellId);   // attiré vers l'attaquant (puis il le repousse de 2)
    }

    /// <summary>Hors ligne, la croix ne le trouve pas : ni attraction, ni -10 %.</summary>
    [Fact]
    public void Le_Minotoror_frappe_hors_ligne_ne_perd_rien()
    {
        var combat = new FightInstance(1, 1);
        var mino = Monstre(-1, Minotoror, 300);
        var (x, y) = MapGeometry.CellToPoint(300);
        var attaquant = Joueur(10, MapGeometry.PointToCell(x + 3, y + 1));   // ni sur sa ligne, ni sur sa colonne
        combat.AddMonster(mino); combat.AddPlayer(attaquant);

        combat.TriggeringAttacker = attaquant;
        var issues = EffectEngine.Resolver(combat, mino, Emplafonnage, 1, mino, "DBE", combat.RoundNumber,
                                           celdaApuntada: mino.CellId, armar: false);
        combat.TriggeringAttacker = null;

        Assert.DoesNotContain(issues, o => o.HechizoOrigen == Emplafonnage && o.NivelOrigen == 4);
        Assert.Equal(300, mino.CellId);
    }

}
