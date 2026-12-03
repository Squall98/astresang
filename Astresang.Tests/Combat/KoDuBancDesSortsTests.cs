using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120 : les KO du banc des sorts de D1a-90, rejoués ici avant d'être crus. Un mannequin hors
    /// d'un anneau ne prend rien, le même dans l'anneau prend le coup : ce KO-là est celui du banc.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class KoDuBancDesSortsTests
    {
        private const int Visee = 300;

        private static int A(int distance) => distance == 0 ? Visee
            : Enumerable.Range(0, 560).Where(c => MapGeometry.Distance(Visee, c) == distance)
                        .OrderBy(c => EnLigne(c) ? 0 : 1).First();

        private static bool EnLigne(int cellule)
        {
            int d = MapGeometry.Distance(Visee, cellule);
            return MapGeometry.GetNeighbors(Visee).Count(v => MapGeometry.Distance(v, cellule) < d) == 1;
        }

        private static async Task<(int Perdu, int Crees)> Jouer(int sort, int distanceDeLaCible, int etatDuLanceur = 0)
        {
            var fight = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = 10, Level = 200, MaxHP = 5000, CurrentHP = 5000, MaxAP = 12, CurrentAP = 12 };
            var cible = new Fighter { Id = -1, IsMonster = true, Level = 200, MaxHP = 5000, CurrentHP = 5000 };
            if (etatDuLanceur != 0) lanceur.Buffs.PonerEstado(etatDuLanceur);
            fight.AddPlayer(lanceur);
            fight.AddOpponent(cible);
            cible.CellId = distanceDeLaCible < 0 ? Enumerable.Range(0, 560).First(c => MapGeometry.Distance(Visee, c) == 9) : A(distanceDeLaCible);
            lanceur.CellId = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(Visee, c) == 5);
            var vise = distanceDeLaCible == 0 ? cible : null;
            await (Task)typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[]
                {
                    null!, fight, lanceur, sort, 1, vise!, Visee, EffectEngine.AlLanzar,
                    SpellEffects.De(sort, 1), false, -1, false, false,
                })!;
            return (5000 - cible.CurrentHP, fight.Todos.Count() - 2);
        }

        [Theory]
        [InlineData(12727, 2)]
        [InlineData(12879, 2)]
        [InlineData(12905, 2)]
        [InlineData(12909, 1)]
        [InlineData(13135, 3)]
        [InlineData(13283, 2)]
        [InlineData(13443, 2)]
        [InlineData(14583, 1)]
        [InlineData(14592, 1)]
        [InlineData(14681, 2)]
        [InlineData(25864, 3)]
        public async Task Le_coup_touche_l_anneau(int sort, int rayon)
            => Assert.True((await Jouer(sort, rayon)).Perdu > 0, "rien dans l'anneau");

        /// <summary>Leurs coups attendent un état du lanceur : sans lui, le mannequin du banc garde sa vie.</summary>
        [Theory]
        [InlineData(12853, 5488)]
        [InlineData(23735, 3360)]
        public async Task Le_coup_attend_l_etat_du_lanceur(int sort, int etat)
        {
            Assert.Equal(0, (await Jouer(sort, 0)).Perdu);
            Assert.True((await Jouer(sort, 0, etat)).Perdu > 0, "rien avec l'état");
        }

        /// <summary>Leurs coups et leur invocation affichés sont des lignes d'aperçu du client (m_flags 16).</summary>
        [Theory]
        [InlineData(13724, false)]
        [InlineData(25802, false)]
        [InlineData(23720, true)]
        public void La_ligne_affichee_n_est_pas_jouee(int sort, bool invocation)
            => Assert.DoesNotContain(SpellEffects.De(sort, 1),
                   e => invocation ? EffectEngine.EsInvocacion(e.EffectId) : EffectEngine.EsDeDano(e.EffectId));

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void Mot_alchimique_invoque_seulement_sur_une_case_vide(int grade)
        {
            const int motAlchimique = 25802, modeleFlacon = 7371;
            var combat = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = 10, MaxHP = 100, CurrentHP = 100 };
            combat.AddPlayer(lanceur);
            lanceur.CellId = 286;

            var aVide = EffectEngine.Resolver(combat, lanceur, motAlchimique, grade, null!,
                EffectEngine.AlLanzar, 1, celdaApuntada: Visee);
            Assert.Contains(aVide, effet => effet.Invoca == modeleFlacon);

            var flacon = new Fighter
            {
                Id = -2, IsMonster = true, MonsterId = modeleFlacon, Invocador = lanceur.Id,
                MaxHP = 100, CurrentHP = 100,
            };
            combat.AddPlayer(flacon);
            flacon.CellId = Visee;
            var surFlacon = EffectEngine.Resolver(combat, lanceur, motAlchimique, grade, flacon,
                EffectEngine.AlLanzar, 1, celdaApuntada: Visee);
            Assert.DoesNotContain(surFlacon, effet => effet.Invoca != 0);
        }

        [Fact]
        public async Task Mot_alchimique_a_la_limite_peut_viser_son_flacon()
        {
            const int motAlchimique = 25802, modeleFlacon = 7371;
            var combat = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = 10, CurrentAP = 6, CurrentHP = 100 };
            var flacon = new Fighter
            {
                Id = -2, IsMonster = true, MonsterId = modeleFlacon, Invocador = lanceur.Id,
                SummonCost = 1, CurrentHP = 100,
            };
            combat.AddPlayer(lanceur);
            combat.AddPlayer(flacon);
            lanceur.CellId = 286;
            flacon.CellId = Visee;
            Assert.Equal(1, FightHandler.UsedSummonCapacity(combat, lanceur));

            var effets = SpellEffects.De(motAlchimique, 1);
            Assert.False((await FightHandler.TryPayCastCostAsync(combat, lanceur, effets, 2,
                _ => Task.CompletedTask, aimedCell: 314)).Paid);
            Assert.Equal(6, lanceur.CurrentAP);

            Assert.True((await FightHandler.TryPayCastCostAsync(combat, lanceur, effets, 2,
                _ => Task.CompletedTask, aimedCell: Visee)).Paid);
            Assert.Equal(4, lanceur.CurrentAP);
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(1, true)]
        [InlineData(2, true)]
        public void Paves_invoque_sur_les_cases_libres_de_sa_zone(int grade, bool occupee)
        {
            const int paves = 13016, bouclier = 5910;
            var combat = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = 10, MaxHP = 100, CurrentHP = 100 };
            var adversaire = new Fighter { Id = -1, IsMonster = true, MaxHP = 100, CurrentHP = 100 };
            combat.AddPlayer(lanceur);
            combat.AddOpponent(adversaire);
            lanceur.CellId = 272;
            adversaire.CellId = occupee ? Visee : 500;

            var zone = new SpellEffect { Forma = occupee ? 'Q' : 'T', Tamano = 1 };
            var cases = EffectEngine.CasillasDelEfecto(zone, lanceur.CellId, Visee);
            Assert.Equal(occupee ? 4 : 3, cases.Count);
            var effets = EffectEngine.Resolver(combat, lanceur, paves, grade, occupee ? adversaire : null!,
                EffectEngine.AlLanzar, 1, celdaApuntada: Visee);

            var invoquees = effets.Where(effet => effet.Invoca == bouclier).Select(effet => effet.CasillaDeLaInvocacion);
            Assert.Equal(cases.OrderBy(c => c), invoquees.OrderBy(c => c));
        }

        [Theory]
        [InlineData(12853, 5554, true)]
        [InlineData(23720, 3360, true)]
        [InlineData(23753, 0, true)]
        [InlineData(12853, 0, false)]
        [InlineData(23720, 0, false)]
        public void Ce_que_le_critere_du_sort_demande(int sort, int etat, bool permis)
        {
            var lanceur = new Fighter { Id = 10, MaxHP = 100, CurrentHP = 100 };
            if (etat != 0) lanceur.Buffs.PonerEstado(etat);
            Assert.Equal(permis, SpellCriteria.Allows(lanceur, sort, 1));
        }
    }
}
