using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Regles
{
    /// <summary>
    /// D1b-188 : les sorts d'une invocation naissent avec leur délai initial (InitialCooldown de leur grade),
    /// comme ceux d'un monstre au début du combat et ceux du joueur. Vu en jeu au Trône de la Cour Sombre (83,
    /// combat #1005) : chaque double de la Doublure (3748) relançait Doublage (4777, délai initial 3) dès son
    /// premier tour, et son propre double aussi : 87 doubles dans la même ronde.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class EsperasDesInvocationsTests
    {
        private const int Doublure = 3748, Doublage = 4777;
        private const int Bombe = 3112;

        private static async Task<Fighter> Invoquer(int modele, int grade, bool estUnDouble)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(s);
            try
            {
                var fight = new FightInstance(1, 1);
                var invocateur = new Fighter
                {
                    Id = -1, TeamId = 1, IsMonster = true, MonsterId = Doublure, GradeIndex = 5, CellId = 300,
                    Level = 206, MaxHP = 3300, CurrentHP = 3300, MaxAP = 8, CurrentAP = 8, MaxMP = 4, CurrentMP = 4,
                };
                var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 120, Level = 200, MaxHP = 1000, CurrentHP = 1000 };
                fight.AddPlayer(joueur);
                fight.AddOpponent(invocateur);

                var invocar = typeof(FightHandler).GetMethod("InvocarAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                var invoque = await (Task<Fighter>)invocar.Invoke(null, new object?[]
                {
                    (NetworkStream?)null, fight, invocateur, modele, grade, 330, 181, estUnDouble,
                })!;
                Assert.NotNull(invoque);
                return invoque;
            }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public async Task Le_double_de_la_Doublure_attend_trois_tours_avant_Doublage()
        {
            var double_ = await Invoquer(Doublure, 6, estUnDouble: true);
            Assert.Contains(double_.HechizosDeInvocado, h => h.Spell == Doublage);
            Assert.True(double_.Recarga.TryGetValue(Doublage, out int attente));
            Assert.Equal(3, attente);
        }

        [Fact]
        public async Task Une_invocation_sans_delai_initial_peut_lancer_tout_de_suite()
        {
            var bombe = await Invoquer(Bombe, 5, estUnDouble: false);
            foreach (var (sort, _) in bombe.HechizosDeInvocado)
                Assert.False(bombe.Recarga.TryGetValue(sort, out int r) && r > 0, $"le sort {sort} attend {r}");
        }
    }
}
