using System;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-248 : Fente du Forgelance (portée 1 à 1, en diagonale seulement) se lance sur une
    /// case d'angle, à deux cases du lanceur : la portée d'un sort en diagonale se compte en pas.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class PorteeEnDiagonaleTests
    {
        private const int Fente = 23753, Jormun = 23268;

        private static int Angle(int depuis, int pas)
        {
            var (x, y) = MapGeometry.CellToPoint(depuis);
            return Enumerable.Range(0, 560).First(c =>
            {
                var (cx, cy) = MapGeometry.CellToPoint(c);
                return MapGeometry.IsValid(c) && cx - x == pas && cy - y == pas;
            });
        }

        [Fact]
        public void Une_case_d_angle_est_a_un_pas_pour_un_sort_en_diagonale()
        {
            int angle = Angle(300, 1);
            Assert.Equal(2, MapGeometry.Distance(300, angle));
            Assert.Equal(1, PorteeEnDiagonale.Mesurer(true, 300, angle));
            Assert.Equal(3, PorteeEnDiagonale.Mesurer(true, 300, Angle(300, 3)));
        }

        [Fact]
        public void Hors_diagonale_ou_sort_ordinaire_rien_ne_change()
        {
            int angle = Angle(300, 1);
            Assert.Equal(2, PorteeEnDiagonale.Mesurer(false, 300, angle));
            int voisine = MapGeometry.GetNeighbors(300).First();
            Assert.Equal(1, PorteeEnDiagonale.Mesurer(true, 300, voisine));
        }

        [Fact]
        public void Fente_est_un_sort_en_diagonale_dans_les_donnees_du_client()
        {
            const int niveauDeFente = 60588;   // SpellLevels.Id de Fente, grade 1
            Assert.Equal((Fente, 1), SpellCriteria.SpellOfLevel(niveauDeFente));
            Assert.True(PorteeEnDiagonale.EnDiagonale(niveauDeFente));
        }

        private static Fighter Combattant(long id, int team, int cell, bool monstre) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 100000, CurrentHP = 100000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = monstre, MonsterId = monstre ? 31 : 0,
        };

        // Le coup direct de Fente passe par le vrai lancer (CastAsync) : il est prouvé au banc des
        // sorts (essais de D1b-248), pas ici. Jormun, lui, frappe par un sort enchaîné.
        [Fact]
        public async Task Jormun_sur_le_lanceur_frappe_autour_de_lui()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Combattant(10, 0, 300, false);
            var ennemi = Combattant(-1, 1, MapGeometry.GetNeighbors(300).First(), true);
            fight.AddPlayer(lanceur);
            fight.AddOpponent(ennemi);
            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, Jormun, 1, lanceur, EffectEngine.AlLanzar, lanceur.CellId);
            Assert.True(ennemi.CurrentHP < 100000, "Jormun sur soi n'a pas frappé");
        }
    }
}
