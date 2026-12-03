using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Donjons
{
    /// <summary>
    /// Étape D1b-57 : la protection d'arrivée d'une vague (« Invulnérable » jusqu'à la fin du premier
    /// tour) part seule. Avant, la ronde suivante retirait tout état 56 du monstre, y compris celui
    /// que sa mécanique venait de lui mettre (Lotus d'Orukam et d'Imagiro à 10 % de PV) : le monstre
    /// devenait tuable en pleine forme Lotus, plus facile que l'officiel.
    /// </summary>
    public class ProtectionDArriveeTests
    {
        private static int _numero;
        private static int Suivant() => ++_numero;

        private static Buff Protection() => new Buff
        {
            EffectId = EffectSupport.AddState, Estado = Vagues.EtatInvulnerable,
            Quien = -1, Disparador = EffectEngine.AlLanzar, CaducaEnRonda = -1, EmpiezaEnRonda = 5,
        };

        /// <summary>Le Lotus (sort 18419 : état 56 pour 4 tours), posé par la mécanique du monstre.</summary>
        private static Buff Lotus() => new Buff
        {
            EffectId = EffectSupport.AddState, Estado = Vagues.EtatInvulnerable, HechizoOrigen = 18419,
            Quien = -7, Disparador = "I", CaducaEnRonda = 9, EmpiezaEnRonda = 5, Dispellable = 3,
        };

        [Fact]
        public void Seule_la_ligne_de_l_arrivee_part_le_Lotus_reste()
        {
            var buffs = new Buffs();
            var arrivee = buffs.Poner(Protection(), Suivant);
            buffs.PonerEstado(Vagues.EtatInvulnerable);
            var lotus = buffs.Poner(Lotus(), Suivant);
            buffs.PonerEstado(Vagues.EtatInvulnerable);

            var partie = Vagues.QuitarLaProteccion(buffs, arrivee.Numero);

            Assert.Same(arrivee, partie);
            Assert.True(buffs.TieneEstado(Vagues.EtatInvulnerable));
            Assert.Contains(lotus, buffs.Puestos);
            Assert.DoesNotContain(arrivee, buffs.Puestos);
        }

        [Fact]
        public void Sans_autre_ligne_l_etat_part_avec_la_protection()
        {
            var buffs = new Buffs();
            var arrivee = buffs.Poner(Protection(), Suivant);
            buffs.PonerEstado(Vagues.EtatInvulnerable);

            Assert.NotNull(Vagues.QuitarLaProteccion(buffs, arrivee.Numero));
            Assert.False(buffs.TieneEstado(Vagues.EtatInvulnerable));
            Assert.Empty(buffs.Puestos);
        }

        [Fact]
        public void Une_ligne_deja_partie_ou_une_autre_ne_se_retire_pas()
        {
            var buffs = new Buffs();
            var lotus = buffs.Poner(Lotus(), Suivant);
            buffs.PonerEstado(Vagues.EtatInvulnerable);

            Assert.Null(Vagues.QuitarLaProteccion(buffs, lotus.Numero + 1000));
            Assert.True(buffs.TieneEstado(Vagues.EtatInvulnerable));
            Assert.Single(buffs.Puestos);
        }
    }
}
