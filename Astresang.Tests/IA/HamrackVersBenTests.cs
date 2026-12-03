using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.IA
{
    /// <summary>
    /// Étape D1b-120, point 5 du tri des donjons (56, Épave du Grolandais) : le Hamrack allait vers le joueur
    /// et ne lançait jamais Gouvernail (2618), le sort qui rend Ben vulnérable. Ses vrais sorts de world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class HamrackVersBenTests
    {
        private const int Hamrack = 2955, Ben = 2877, Gouvernail = 2618;
        private const int Centre = 300;

        [Fact]
        public void Le_Hamrack_va_vers_Ben()
        {
            int deBen = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(Centre, c) == 6);
            int duJoueur = Enumerable.Range(0, 560).Last(c => MapGeometry.Distance(Centre, c) == 6);
            var hamrack = new Fighter
            {
                Id = -2, TeamId = 1, CellId = Centre, IsMonster = true, MonsterId = Hamrack, Level = 150,
                MaxHP = 3400, CurrentHP = 3400, MaxAP = 12, CurrentAP = 12, MaxMP = 2, CurrentMP = 2,
            };
            hamrack.SpellIds.AddRange(new[] { 682, Gouvernail });
            var ben = new Fighter { Id = -1, TeamId = 1, CellId = deBen, IsMonster = true, MonsterId = Ben, MaxHP = 7200, CurrentHP = 7200 };
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = duJoueur, Level = 200, MaxHP = 5000, CurrentHP = 5000 };
            var plateau = new MonsterTactics.Board { Fighters = new[] { hamrack, ben, joueur } };

            var chemin = MonsterTactics.Reposition(plateau, hamrack, FightHandler.TacticsOf(hamrack, 1));

            Assert.Equal(4, MapGeometry.Distance(chemin.Last(), deBen));     // ses 2 PM, vers Ben
        }
    }
}
