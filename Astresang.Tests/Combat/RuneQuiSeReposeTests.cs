using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// D1b-236 (donjon 149) : la rune 28986 ne s'use pas en partant et son grade 3 la repose sur sa case (2022 grade 2).
    /// Chaque départ en ajoutait une : le nombre doublait à chaque ronde (combat 2830 : 275 coups au début d'un tour,
    /// le personnage mort de runes à 46-54). La rune reposée remplace l'ancienne.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class RuneQuiSeReposeTests
    {
        private static Fighter Combattant(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 500000, CurrentHP = 500000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, MonsterId = team == 1 ? 7827 : 0,
        };

        [Fact]
        public void La_meme_rune_reposee_remplace_l_ancienne()
        {
            var fight = new FightInstance(1, 1);
            var vieille = fight.Poner(new Glifo(-1, new List<int> { 216 }, 28986, 2, 0, 0, "a,A", Disparo.AlPisarYAlEmpezar) { Tipo = 2022 });
            var autreLanceur = fight.Poner(new Glifo(-2, new List<int> { 216 }, 28986, 2, 0, 0, "a,A", Disparo.AlPisarYAlEmpezar) { Tipo = 2022 });
            var autreCase = fight.Poner(new Glifo(-1, new List<int> { 217 }, 28986, 2, 0, 0, "a,A", Disparo.AlPisarYAlEmpezar) { Tipo = 2022 });

            var remplacees = EffectEngine.RemplacerLaMemeRune(fight, -1, 28986, new List<int> { 216 });

            Assert.Equal(new[] { vieille }, remplacees);
            Assert.True(vieille.Gastado);
            Assert.False(autreLanceur.Gastado);
            Assert.False(autreCase.Gastado);
        }

        [Fact]
        public async Task La_rune_28986_ne_se_multiplie_pas_aux_debuts_de_tour()
        {
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, 300);
            var joueur = Combattant(10, 0, 216);
            fight.AddMonster(monstre);
            fight.AddPlayer(joueur);
            fight.StartFight();

            var lancer = (Task)typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object?[] { null, fight, monstre, 28986, 1, joueur, joueur.CellId, EffectEngine.AlLanzar,
                                              SpellEffects.De(28986, 1), false, -1, false, false })!;
            await lancer;
            Assert.Equal(1, fight.Glifos.Count(g => g.Tipo == 2022 && g.Cubre(216)));

            var disparar = typeof(FightHandler).GetMethod("DispararLosGlifosAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            for (int tour = 0; tour < 6; tour++)
            {
                await (Task)disparar.Invoke(null, new object?[] { null, fight, joueur, false, false, false })!;
                // Sans la correction : 2, 4, 8, 16… runes sur la case.
                Assert.Equal(1, fight.Glifos.Count(g => g.Tipo == 2022 && g.Cubre(216) && !g.Gastado));
            }
        }
    }
}
