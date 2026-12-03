using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-233, lot D1b-233l : Renfort du Féca (13020). Visé sur un allié, il lui fait lancer 13043 par le
    /// Féca : un 4 (téléportation) dont la zone est la ligne depuis le lanceur qui s'arrête à la cible (l0/63,
    /// isStopAtTarget). Le Féca suit la ligne et arrive au contact de l'allié. Avant, la case prise de l'allié
    /// annulait le saut pour un joueur (seul un monstre arrivait au contact). Les lignes sont celles du catalogue.
    /// </summary>
    public class RenfortTests
    {
        private const int Renfort = 13020;

        private static Fighter Joueur(long id, int cell) => new()
        {
            Id = id, TeamId = 0, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
        };

        private static int Decale(int cell, int dx, int dy)
        {
            var (x, y) = MapGeometry.CellToPoint(cell);
            return MapGeometry.PointToCell(x + dx, y + dy);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void Vise_sur_un_allie_le_Feca_arrive_a_son_contact_sur_la_ligne(int grade)
        {
            var combat = new FightInstance(233911, 1);
            int depart = 300;
            int allie = Decale(depart, 4, 0);
            var feca = Joueur(10, depart);
            var ami = Joueur(11, allie);
            combat.AddPlayer(feca);
            combat.AddPlayer(ami);

            EffectEngine.Resolver(combat, feca, Renfort, grade, ami, EffectEngine.AlLanzar, combat.RoundNumber,
                                  celdaApuntada: allie);

            Assert.Equal(allie, ami.CellId);
            Assert.Equal(Decale(depart, 3, 0), feca.CellId);
        }

        [Fact]
        public void Quelqu_un_sur_la_ligne_arrete_le_Feca_devant_lui()
        {
            var combat = new FightInstance(233912, 1);
            int depart = 300;
            int allie = Decale(depart, 4, 0);
            int entre = Decale(depart, 2, 0);
            var feca = Joueur(10, depart);
            var ami = Joueur(11, allie);
            var autre = Joueur(12, entre);
            combat.AddPlayer(feca);
            combat.AddPlayer(ami);
            combat.AddPlayer(autre);

            EffectEngine.Resolver(combat, feca, Renfort, 1, ami, EffectEngine.AlLanzar, combat.RoundNumber,
                                  celdaApuntada: allie);

            Assert.Equal(Decale(depart, 1, 0), feca.CellId);
            Assert.Equal(entre, autre.CellId);
        }
    }
}
