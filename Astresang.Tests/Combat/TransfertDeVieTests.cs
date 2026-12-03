using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-233, lot D1b-233k : le transfert de vie (90) d'un sort qui le donne à plusieurs alliés. Le montant
    /// est lu dans la vie du donneur ligne par ligne, avant que rien ne soit payé : 13234 grade 2 (90 %, lancé par
    /// Mot de Solidarité) donnait deux fois 90 % et laissait le donneur à 0 sans le faire mourir. Il garde un point
    /// de vie, comme le moteur le dit. Les lignes sont celles du catalogue.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class TransfertDeVieTests
    {
        private const int Solidarite = 13234, EtatDuMot = 4157;

        private static Fighter Combattant(long id, int cell, int vie, int vieMax) => new()
        {
            Id = id, TeamId = 0, CellId = cell, MaxHP = vieMax, CurrentHP = vie, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
        };

        [Fact]
        public async Task Le_donneur_de_deux_transferts_garde_un_point_de_vie()
        {
            var fight = new FightInstance(233901, 1);
            var donneur = Combattant(10, 300, 1000, 1000);
            var premier = Combattant(11, 330, 100, 5000);
            var second = Combattant(12, 270, 100, 5000);
            fight.AddPlayer(donneur);
            fight.AddPlayer(premier);
            fight.AddPlayer(second);
            premier.Buffs.PonerEstado(EtatDuMot);
            second.Buffs.PonerEstado(EtatDuMot);

            await FightHandler.AplicarEfectosAsync(null, fight, donneur, Solidarite, 2, donneur, EffectEngine.AlLanzar, donneur.CellId);

            Assert.Equal(1, donneur.CurrentHP);
            Assert.True(donneur.IsAlive);
            // ce que le donneur a perdu, les deux l'ont reçu : 900 au premier, 99 au second
            Assert.Equal(999, premier.CurrentHP - 100 + second.CurrentHP - 100);
        }

        [Fact]
        public async Task Un_seul_transfert_reste_ce_qu_il_etait()
        {
            var fight = new FightInstance(233902, 1);
            var donneur = Combattant(10, 300, 1000, 1000);
            var seul = Combattant(11, 330, 100, 5000);
            fight.AddPlayer(donneur);
            fight.AddPlayer(seul);
            seul.Buffs.PonerEstado(EtatDuMot);

            await FightHandler.AplicarEfectosAsync(null, fight, donneur, Solidarite, 2, donneur, EffectEngine.AlLanzar, donneur.CellId);

            Assert.Equal(100, donneur.CurrentHP);
            Assert.Equal(1000, seul.CurrentHP);
        }
    }
}
