using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Effet 406 (« retire les effets du sort ») avec un délai : il attend sa ronde. Bouclier Élémentaire
    /// (13682) porte « 406 sur 13682, délai 2 » après sa résistance et son état 3645 ; avant (étape D1b-233),
    /// le 406 partait tout de suite et retirait ce que le même lancer venait de poser.
    /// </summary>
    public class RetraitDuSortRetardeTests
    {
        private const int BouclierElementaire = 13682;
        private const int EtatDuBouclier = 3645;

        private static Fighter Vivo(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, Level = 200,
            MaxHP = 500, CurrentHP = 500, MaxAP = 12, CurrentAP = 12,
        };

        [Fact]
        public void Bouclier_elementaire_garde_ce_qu_il_vient_de_poser()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var allie = Vivo(11, 0, 302);
            fight.AddPlayer(lanceur);
            fight.AddPlayer(allie);

            EffectEngine.Resolver(fight, lanceur, BouclierElementaire, 1, allie, EffectEngine.AlLanzar,
                                  fight.RoundNumber, celdaApuntada: allie.CellId);

            Assert.Contains(allie.Buffs.Puestos, b => b.EffectId == 1076 && b.HechizoOrigen == BouclierElementaire && !b.Pendiente);
            Assert.True(allie.Buffs.TieneEstado(EtatDuBouclier));
            Assert.Contains(allie.Buffs.Puestos, b => b.EffectId == 406 && b.Pendiente);
        }

        [Fact]
        public void Le_retrait_part_a_sa_ronde_et_enleve_le_bouclier()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var allie = Vivo(11, 0, 302);
            fight.AddPlayer(lanceur);
            fight.AddPlayer(allie);
            int ronde = fight.RoundNumber;

            EffectEngine.Resolver(fight, lanceur, BouclierElementaire, 1, allie, EffectEngine.AlLanzar,
                                  ronde, celdaApuntada: allie.CellId);

            Assert.DoesNotContain(EffectEngine.ActivateDuePending(fight, ronde + 1), r => r.Target == allie);
            var parti = Assert.Single(EffectEngine.ActivateDuePending(fight, ronde + 2), r => r.Target == allie);
            Assert.NotEmpty(parti.Quitados);
            Assert.DoesNotContain(allie.Buffs.Puestos, b => b.HechizoOrigen == BouclierElementaire);
            Assert.False(allie.Buffs.TieneEstado(EtatDuBouclier));
        }
    }
}
