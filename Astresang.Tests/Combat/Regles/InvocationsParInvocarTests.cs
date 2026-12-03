using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Regles
{
    /// <summary>
    /// D1b-131: the summons through the fight's own InvocarAsync. The bomb is the failing case;
    /// beside it one witness per family: resistances, tackle, no bonus, a double, a monster that summons.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class InvocationsParInvocarTests
    {
        private const int Bombe = 3112, GradeDeBombe = 5;
        private const int Pupille = 3522, GradeDePupille = 5;
        private const int AvecTacle = 8072;
        private const int SansBonus = 101;

        private static Fighter Invocateur(bool monstre)
        {
            var f = new Fighter
            {
                Id = monstre ? -1 : 10, TeamId = monstre ? 1 : 0, IsMonster = monstre, CellId = 300, Level = 200,
                MaxHP = 4321, CurrentHP = 4321, MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
                Strength = 900, Intelligence = 300, Chance = 200, Agility = 400,
                EarthDamage = 120, FireDamage = 30, WaterDamage = 20, AirDamage = 10,
                EarthResPct = 31, FireResPct = -15, WaterResPct = 8, AirResPct = 50, NeutralResPct = 22,
            };
            f.Otras[12] = 260;
            f.Otras[26] = 5;
            f.Otras[Placaje.Huida] = 75;
            f.Otras[Placaje.Bloqueo] = 91;
            return f;
        }

        private static async Task<Fighter> Invoquer(int modele, int grade, bool parUnMonstre = false, bool estUnDouble = false)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer("combat.tacle", "true", "test");
            ReglagesServeur.Remplacer(s);
            try
            {
                var fight = new FightInstance(1, 1);
                var invocateur = Invocateur(parUnMonstre);
                var autre = new Fighter
                {
                    Id = parUnMonstre ? 10 : -1, TeamId = parUnMonstre ? 0 : 1, IsMonster = !parUnMonstre,
                    CellId = 120, Level = 200, MaxHP = 1000, CurrentHP = 1000,
                };
                fight.AddPlayer(parUnMonstre ? autre : invocateur);
                fight.AddOpponent(parUnMonstre ? invocateur : autre);

                var invocar = typeof(FightHandler).GetMethod("InvocarAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                var tache = (Task<Fighter>)invocar.Invoke(null, new object?[]
                {
                    (NetworkStream?)null, fight, invocateur, modele, grade, 330, 181, estUnDouble,
                })!;
                var invoque = await tache;
                Assert.NotNull(invoque);
                return invoque;
            }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public async Task A_Rogues_bomb_at_200_has_his_damage_and_not_1050()
        {
            var bombe = await Invoquer(Bombe, GradeDeBombe);
            Assert.Equal(120, bombe.EarthDamage);
            Assert.Equal(30, bombe.FireDamage);
            Assert.Equal(20, bombe.WaterDamage);
            Assert.Equal(10, bombe.AirDamage);
            Assert.Equal(900, bombe.Strength);
        }

        [Fact]
        public async Task A_summon_with_resistances_takes_half_of_its_summoners()
        {
            var pupille = await Invoquer(Pupille, GradeDePupille);
            Assert.Equal(15, pupille.EarthResPct);
            Assert.Equal(-7, pupille.FireResPct);
            Assert.Equal(25, pupille.AirResPct);
            Assert.Equal(37, pupille.Otra(Placaje.Huida));
        }

        [Fact]
        public async Task A_summon_with_tackle_takes_half_of_its_summoners()
        {
            var invoque = await Invoquer(AvecTacle, 1);
            Assert.Equal(45, invoque.Otra(Placaje.Bloqueo));
            Assert.Equal(450, invoque.Strength);
            Assert.Equal(60, invoque.EarthDamage);
        }

        [Fact]
        public async Task A_summon_without_bonus_keeps_its_grade()
        {
            var receta = Summons.De(SansBonus, 1);
            Assert.Empty(receta.Bonus);
            var invoque = await Invoquer(SansBonus, 1);
            Assert.Equal(receta.Fuerza, invoque.Strength);
            Assert.Equal(receta.Agilidad, invoque.Agility);
            Assert.Equal(receta.ResistenciaTierra, invoque.EarthResPct);
            Assert.Equal(receta.Agilidad / 10, invoque.Otra(Placaje.Bloqueo));
            Assert.Equal(0, invoque.EarthDamage);
        }

        [Fact]
        public async Task A_double_is_left_as_it_was()
        {
            var receta = Summons.De(Pupille, GradeDePupille);
            var sosie = await Invoquer(Pupille, GradeDePupille, estUnDouble: true);
            Assert.Equal(4321, sosie.MaxHP);
            Assert.Equal(0, sosie.Strength);
            Assert.Equal(0, sosie.EarthDamage);
            Assert.Equal(receta.ResistenciaTierra, sosie.EarthResPct);
        }

        [Fact]
        public async Task A_monster_that_summons_is_left_as_it_was()
        {
            var bombe = await Invoquer(Bombe, GradeDeBombe, parUnMonstre: true);
            Assert.Equal(1050, bombe.EarthDamage);
            Assert.Equal(1050, bombe.Strength);

            var pupille = await Invoquer(Pupille, GradeDePupille, parUnMonstre: true);
            Assert.Equal(140 + 525, pupille.Strength);
            Assert.Equal(0, pupille.EarthResPct);
        }

        [Fact]
        public void The_setting_stays_on_by_default()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(s);
            try { Assert.True(Summons.ConBonus); }
            finally { ReglagesServeur.Remplacer(null); }
        }
    }
}
