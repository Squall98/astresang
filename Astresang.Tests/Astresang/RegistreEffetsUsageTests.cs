using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Objets;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-68 (course notée par D1b-63) : deux joueurs qui utilisent leur premier objet en même temps
    /// au démarrage ne lisent plus un registre des effets à moitié rempli.
    /// </summary>
    public sealed class RegistreEffetsUsageTests
    {
        private static EffetUsage Effet(int id)
            => new(id, "essai " + id, (_, _, _) => new Prevision(1), (_, _, _) => Task.CompletedTask);

        [Fact]
        public void Qui_arrive_pendant_la_lecture_attend_qu_elle_finisse()
        {
            using var commencee = new ManualResetEventSlim();
            using var reprendre = new ManualResetEventSlim();

            IEnumerable<EffetUsage> Lente()
            {
                yield return Effet(110);
                commencee.Set();
                reprendre.Wait(TimeSpan.FromSeconds(10));   // le premier joueur est au milieu de la lecture
                yield return Effet(2820);
            }

            var registre = new RegistreEffetsUsage(Lente);
            var premier = Task.Run(() => registre.Traitement(110));
            Assert.True(commencee.Wait(TimeSpan.FromSeconds(10)));

            // Le second joueur arrive pendant la lecture : avant D1b-68, il voyait un registre sans 2820.
            var second = Task.Run(() => registre.Traitement(2820));
            Assert.False(second.Wait(200));                 // il attend, au lieu de répondre « inconnu »
            reprendre.Set();

            Assert.NotNull(premier.Result);
            Assert.NotNull(second.Result);
            Assert.Equal(new[] { 110, 2820 }, registre.Tous().Select(e => e.Effet));
        }

        [Fact]
        public void Une_lecture_ratee_est_refaite_et_une_question_pendant_la_lecture_ne_boucle_pas()
        {
            int essais = 0;
            RegistreEffetsUsage? registre = null;
            IEnumerable<EffetUsage> Source()
            {
                essais++;
                if (essais == 1) throw new InvalidOperationException("déclarant cassé");
                // Un déclarant qui interroge le registre pendant sa propre lecture : réponse tout de suite.
                Assert.Null(registre!.Traitement(605));
                return new[] { Effet(605) };
            }

            registre = new RegistreEffetsUsage(Source);
            Assert.Null(registre.Traitement(605));          // première lecture ratée : notée, pas retenue
            Assert.NotNull(registre.Traitement(605));       // refaite au prochain appel
            Assert.NotNull(registre.Traitement(605));
            Assert.Equal(2, essais);                         // puis plus jamais relue

            // Un traitement inscrit à la main garde sa place face à la découverte (comme avant).
            var main = new RegistreEffetsUsage(() => new[] { Effet(611) });
            var remplace = new EffetUsage(611, "étape plus récente", (_, _, _) => new Prevision(2), (_, _, _) => Task.CompletedTask);
            main.Inscrire(remplace);
            Assert.Same(remplace, main.Traitement(611));
        }

        [Fact]
        public void Le_registre_du_serveur_a_tous_ses_effets_pour_des_joueurs_simultanes()
        {
            var reponses = Enumerable.Range(0, 16)
                .Select(_ => Task.Run(() => UsageObjets.Traitement(110) != null && UsageObjets.Traitement(2820) != null))
                .ToArray();
            Task.WaitAll(reponses);
            Assert.All(reponses, r => Assert.True(r.Result));
        }
    }
}
