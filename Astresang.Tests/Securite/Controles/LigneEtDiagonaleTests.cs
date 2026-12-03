using System.Collections.Generic;
using Astresang.Server.Securite.Controles;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Securite.Controles;

/// <summary>
/// Le contrôle du lancer (étape D1b-233) : un sort « en ligne et en diagonale » se lance sur l'une ou l'autre
/// (Pivot, Boussole, Exode : refusés en diagonale avant) ; un sort « en diagonale » seul, seulement en diagonale.
/// </summary>
public class LigneEtDiagonaleTests
{
    private static readonly (int X, int Y) Centre = MapGeometry.CellToPoint(300);
    private static readonly HashSet<int> Rien = new();

    private static int C(int dx, int dy)
    {
        int cell = MapGeometry.PointToCell(Centre.X + dx, Centre.Y + dy);
        Assert.True(cell >= 0, $"Pas de case en ({dx},{dy}) autour de 300.");
        return cell;
    }

    [Fact]
    public void En_ligne_et_en_diagonale_passe_dans_les_deux_cas()
    {
        Assert.True(ControleSorts.Lancer(C(0, 0), C(3, 0), false, enLigne: true, Rien, enDiagonale: true).Accepte);
        Assert.True(ControleSorts.Lancer(C(0, 0), C(2, 2), false, enLigne: true, Rien, enDiagonale: true).Accepte);
        Assert.False(ControleSorts.Lancer(C(0, 0), C(2, 1), false, enLigne: true, Rien, enDiagonale: true).Accepte);
    }

    [Fact]
    public void En_diagonale_seul_refuse_la_ligne()
    {
        Assert.True(ControleSorts.Lancer(C(0, 0), C(1, 1), false, enLigne: false, Rien, enDiagonale: true).Accepte);
        Assert.False(ControleSorts.Lancer(C(0, 0), C(2, 0), false, enLigne: false, Rien, enDiagonale: true).Accepte);
    }

    [Fact]
    public void En_ligne_seul_refuse_toujours_la_diagonale()
    {
        Assert.True(ControleSorts.Lancer(C(0, 0), C(0, 4), false, enLigne: true, Rien).Accepte);
        Assert.False(ControleSorts.Lancer(C(0, 0), C(2, 2), false, enLigne: true, Rien).Accepte);
    }
}
