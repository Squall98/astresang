using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Relecture;

[Collection("Réglages du serveur")]
public class TactiqueJ03RelectureTests
{
    [Fact]
    public void Le_Hamrack_planifie_Gouvernail_sur_Ben_au_contact()
    {
        const int gouvernail = 2618;
        const int centre = 300;
        const int modeleBen = 2877;
        int voisin = MapGeometry.GetNeighbors(centre).First();
        int loin = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(centre, c) == 6);
        var hamrack = new Fighter
        {
            Id = -2, TeamId = 1, CellId = centre, IsMonster = true, MonsterId = 2955,
            Level = 150, MaxHP = 3400, CurrentHP = 3400, MaxAP = 12, CurrentAP = 12,
        };
        hamrack.SpellIds.Add(gouvernail);
        var ben = new Fighter
        {
            Id = -1, TeamId = 1, CellId = voisin, IsMonster = true, MonsterId = modeleBen,
            MaxHP = 7200, CurrentHP = 7200,
        };
        var joueur = new Fighter { Id = 10, TeamId = 0, CellId = loin, MaxHP = 5000, CurrentHP = 5000 };
        var plateau = new MonsterTactics.Board { Fighters = new[] { hamrack, ben, joueur } };
        var catalogue = Assert.Single(FightHandler.TacticsOf(hamrack, 1));
        Assert.True(catalogue.Offensive);
        Assert.Equal(1, catalogue.MaxRange);
        Assert.True(SpellCriteria.Allows(hamrack, gouvernail, catalogue.Grade));

        // La copie de mission ne contient pas parcours.json. Reproduire ici ses valeurs dans la tactique.
        var sort = new MonsterTactics.Spell
        {
            Id = catalogue.Id, Grade = catalogue.Grade, Cost = 0,
            MinRange = catalogue.MinRange, MaxRange = catalogue.MaxRange,
            Damage = catalogue.Damage, Zone = catalogue.Zone, Utility = catalogue.Utility, OnlyAlly = modeleBen,
        };

        var action = MonsterTactics.Next(plateau, hamrack, new[] { sort });

        Assert.NotNull(action);
        Assert.Same(ben, action.Target);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public void Nagate_peut_invoquer_sur_une_case_libre_dans_toute_sa_portee(int distanceLibre)
    {
        const int invocation = 16847;
        const int centre = 300;
        int celluleLibre = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(centre, c) == distanceLibre);
        int celluleEnnemie = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(centre, c) == 16);
        var nagate = new Fighter
        {
            Id = -1, TeamId = 1, CellId = centre, IsMonster = true, MonsterId = 6256,
            Level = 130, MaxHP = 4900, CurrentHP = 4900, MaxAP = 9, CurrentAP = 9,
        };
        nagate.SpellIds.Add(invocation);
        var joueur = new Fighter { Id = 10, TeamId = 0, CellId = celluleEnnemie, MaxHP = 5000, CurrentHP = 5000 };
        var plateau = new MonsterTactics.Board
        {
            Fighters = new[] { nagate, joueur },
            Walkable = c => c == centre || c == celluleEnnemie || c == celluleLibre,
        };
        var sort = Assert.Single(FightHandler.TacticsOf(nagate, 1));
        Assert.InRange(distanceLibre, sort.MinRange, sort.MaxRange);
        Assert.True(SpellCriteria.Allows(nagate, sort.Id, sort.Grade));

        var action = MonsterTactics.Next(plateau, nagate, new[] { sort });

        Assert.NotNull(action);
        Assert.Equal(invocation, action.Spell.Id);
        Assert.Equal(celluleLibre, action.TargetCell);
    }
}
