using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Un sort de joueur dont toutes les lignes lues attendent un déclencheur ne posait rien au lancer, et
    /// donc rien n'était accroché : il ne partait jamais (étape D1b-233). Distribution (14577, « 1160 a,A
    /// sous D|XD ») s'accroche maintenant à sa cible ; Maladresse d'Arme (24030, « 1017 C sous DCAC »,
    /// à côté d'un 2809 pour le client seul qui dit 2 tours) à son lanceur, pour ces 2 tours.
    /// </summary>
    public class SortSansRienAuLancerTests
    {
        private const int Distribution = 14577;
        private const int MaladresseDArme = 24030;
        private const int BouclierElementaire = 13682;

        private static Fighter Vivo(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, Level = 200,
            MaxHP = 500, CurrentHP = 500, MaxAP = 12, CurrentAP = 12,
        };

        [Fact]
        public void Distribution_est_accrochee_a_sa_cible()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var cible = Vivo(-1, 1, 302);
            cible.IsMonster = true;
            fight.AddPlayer(lanceur);
            fight.AddMonster(cible);
            int ronde = fight.RoundNumber;

            var hechos = EffectEngine.Resolver(fight, lanceur, Distribution, 1, cible, EffectEngine.AlLanzar,
                                               ronde, celdaApuntada: cible.CellId);
            var marca = Assert.Single(hechos);
            Assert.True(marca.EnganchePendiente);
            Assert.Same(cible, marca.Sobre);

            FightHandler.EngancharLoPendiente(hechos, Distribution, 1, lanceur.Id, ronde);

            var enganche = Assert.Single(cible.Buffs.ActiveSpells, a => a.Hechizo == Distribution);
            Assert.Equal(lanceur.Id, enganche.Lanzador);
            Assert.Equal(ronde + 1, enganche.CaducaEnRonda);
            Assert.DoesNotContain(lanceur.Buffs.ActiveSpells, a => a.Hechizo == Distribution);
        }

        [Fact]
        public void Maladresse_d_arme_est_accrochee_au_lanceur_pour_les_2_tours_de_sa_fiche()
        {
            Assert.Equal(2, SpellEffects.DuracionDeLaFicha(MaladresseDArme, 1));

            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var autre = Vivo(-1, 1, 330);
            autre.IsMonster = true;
            fight.AddPlayer(lanceur);
            fight.AddMonster(autre);
            int ronde = fight.RoundNumber;

            var hechos = EffectEngine.Resolver(fight, lanceur, MaladresseDArme, 1, lanceur, EffectEngine.AlLanzar,
                                               ronde, celdaApuntada: lanceur.CellId);
            FightHandler.EngancharLoPendiente(hechos, MaladresseDArme, 1, lanceur.Id, ronde);

            var enganche = Assert.Single(lanceur.Buffs.ActiveSpells, a => a.Hechizo == MaladresseDArme);
            Assert.Equal(ronde + 2, enganche.CaducaEnRonda);
            Assert.DoesNotContain(autre.Buffs.ActiveSpells, a => a.Hechizo == MaladresseDArme);
        }

        [Fact]
        public void Un_sort_qui_pose_quelque_chose_au_lancer_ne_recoit_pas_de_marque_en_plus()
        {
            // Bouclier Élémentaire pose sa résistance au lancer : ses lignes sous DN, DE… s'accrochent comme avant.
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var allie = Vivo(11, 0, 302);
            fight.AddPlayer(lanceur);
            fight.AddPlayer(allie);

            var hechos = EffectEngine.Resolver(fight, lanceur, BouclierElementaire, 1, allie, EffectEngine.AlLanzar,
                                               fight.RoundNumber, celdaApuntada: allie.CellId);

            Assert.DoesNotContain(hechos, o => o.EnganchePendiente && o.HechizoOrigen == BouclierElementaire);
        }
    }
}
