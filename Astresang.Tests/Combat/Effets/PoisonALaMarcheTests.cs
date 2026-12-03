using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Etape D1b-233 (lot D1b-233h) : vu en jeu le 29/11, le Sadida lance 13517 (grade 1) sur un monstre, qui
    /// marche a la ronde 2 sans que le poison de 29640 parte. 13517 lance 29640 au grade 3 (1160) ET au
    /// grade 1 (2960) ; le grade 3 porte « 1160 A CCMPARR -> 29640 g4 », le poison arme quand la cible marche.
    /// Les sorts lus sont ceux de world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class PoisonALaMarcheTests
    {
        private const int Sort = 13517, Poison = 29640;

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private static (FightInstance Fight, Fighter Sadida, Fighter Monstre) Combat()
        {
            var fight = new FightInstance(1, 1);
            var sadida = new Fighter
            {
                Id = 10, TeamId = 0, CellId = 300, Level = 200, MaxHP = 2000, CurrentHP = 2000,
                MaxAP = 11, CurrentAP = 11, MaxMP = 5, CurrentMP = 5, Strength = 300, Initiative = 900,
            };
            var monstre = new Fighter
            {
                Id = -1, TeamId = 1, CellId = CaseA(300, 4), Level = 50, MaxHP = 5000, CurrentHP = 5000,
                MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, IsMonster = true, MonsterId = 31,
            };
            fight.AddPlayer(sadida);
            fight.AddOpponent(monstre);
            return (fight, sadida, monstre);
        }

        [Fact]
        public async Task Le_grade_3_de_29640_est_accroche_au_monstre_vise_par_13517()
        {
            var (fight, sadida, monstre) = Combat();
            await FightHandler.AplicarEfectosAsync(null, fight, sadida, Sort, 1, monstre, EffectEngine.AlLanzar, monstre.CellId);

            Assert.Contains(monstre.Buffs.ActiveSpells, e => e.Hechizo == Poison && e.Grado == 3);
        }

        [Fact]
        public async Task Le_monstre_qui_marche_apres_13517_prend_le_poison_de_29640()
        {
            var (fight, sadida, monstre) = Combat();
            await FightHandler.AplicarEfectosAsync(null, fight, sadida, Sort, 1, monstre, EffectEngine.AlLanzar, monstre.CellId);
            Assert.DoesNotContain(monstre.Buffs.ActiveSpells, e => e.Hechizo == Poison && e.Grado == 4);

            // Il marche d'une case en s'eloignant du Sadida, par la marche des monstres (ronde 2 du combat vu
            // en jeu, de 216 a 187) : elle ne declenchait jamais CCMPARR.
            int depart = monstre.CellId;
            int arrivee = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depart, c) == 1
                                                            && MapGeometry.Distance(sadida.CellId, c) == 5);
            Assert.True(await FightHandler.MonsterWalkAsync(null, fight, monstre, new List<int> { depart, arrivee }));

            Assert.Equal(arrivee, monstre.CellId);
            Assert.Contains(monstre.Buffs.ActiveSpells, e => e.Hechizo == Poison && e.Grado == 4);
        }

        [Fact]
        public async Task Un_monstre_qui_ne_marche_pas_ne_prend_pas_le_poison()
        {
            var (fight, sadida, monstre) = Combat();
            await FightHandler.AplicarEfectosAsync(null, fight, sadida, Sort, 1, monstre, EffectEngine.AlLanzar, monstre.CellId);
            Assert.True(await FightHandler.MonsterWalkAsync(null, fight, monstre, new List<int> { monstre.CellId }));
            Assert.DoesNotContain(monstre.Buffs.ActiveSpells, e => e.Hechizo == Poison && e.Grado == 4);
        }
    }
}
