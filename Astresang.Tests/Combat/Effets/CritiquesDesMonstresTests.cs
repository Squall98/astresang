using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1a-67 : les monstres font des coups critiques, au taux de leurs sorts (officiel). Avant,
    /// le dé ne roulait que sur un sort portant un 287 (Motivation captivante) : aucun autre monstre ne
    /// sortait jamais de critique, et les listes d'effets critiques de leurs sorts ne servaient pas.
    /// Le hasard passe par le dé du combat (<c>fight.Dado</c>), jamais par un <c>new Random()</c>.
    /// </summary>
    public class CritiquesDesMonstresTests
    {
        /// <summary>Sort 10198 (monstre 31), grade 1 : 10 % de critique, 13 à 16 normal, 19 à 24 en critique.</summary>
        private const int SortDeMonstre = 10198;

        private static Fighter Monstre(long id = -1) => new()
        {
            Id = id, TeamId = 1, CellId = 300, MaxHP = 1000, CurrentHP = 1000, Level = 50,
            MaxAP = 6, CurrentAP = 6, IsMonster = true, MonsterId = 31,
        };

        [Fact]
        public void Allume_le_taux_est_celui_du_sort_plus_le_287_et_la_caracteristique_18()
        {
            var m = Monstre();
            Assert.Equal(10, FightHandler.ProbabiliteCritiqueDuMonstre(m, 10, 0, 1, allume: true));
            Assert.Equal(30, FightHandler.ProbabiliteCritiqueDuMonstre(m, 10, 20, 1, allume: true));
            m.CriticalBonus = 5;
            Assert.Equal(15, FightHandler.ProbabiliteCritiqueDuMonstre(m, 10, 0, 1, allume: true));
        }

        [Fact]
        public void Coupe_seul_un_287_donne_un_critique_comme_avant()
        {
            var m = Monstre();
            Assert.Equal(0, FightHandler.ProbabiliteCritiqueDuMonstre(m, 10, 0, 1, allume: false));
            Assert.Equal(30, FightHandler.ProbabiliteCritiqueDuMonstre(m, 10, 20, 1, allume: false));
        }

        [Fact]
        public void Le_reglage_est_allume_par_defaut_et_se_coupe()
        {
            ReglagesServeur.Remplacer(null);
            Assert.True(ReglagesCritiquesMonstres.Allumes());
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer(ReglagesCritiquesMonstres.Cle, "false", "test");
            ReglagesServeur.Remplacer(s);
            try { Assert.False(ReglagesCritiquesMonstres.Allumes()); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void Zero_ne_tire_pas_le_de_et_cent_sort_toujours()
        {
            var dado = new DadoDeCombate(42);
            var temoin = new DadoDeCombate(42);
            Assert.False(FightHandler.TirerCritiqueDuMonstre(dado, 0));
            Assert.True(FightHandler.TirerCritiqueDuMonstre(dado, 100));
            // Aucun tirage consommé : la série reste celle du témoin.
            Assert.Equal(temoin.Entre(0, 1000), dado.Entre(0, 1000));
        }

        [Theory]
        [InlineData(5)]
        [InlineData(10)]
        [InlineData(15)]
        [InlineData(25)]
        public void Mesure_sur_vingt_mille_lancers_la_frequence_suit_le_taux(int taux)
        {
            // Mesure : 20 000 lancers au dé d'un combat ; l'écart toléré (±1,2 point) est plus de
            // quatre écarts-types à 25 %. Avant D1a-67 : 0 critique, quel que soit le taux du sort.
            const int lancers = 20_000;
            var dado = new DadoDeCombate(6767 + taux);
            int critiques = Enumerable.Range(0, lancers).Count(_ => FightHandler.TirerCritiqueDuMonstre(dado, taux));
            double pourcent = 100.0 * critiques / lancers;
            Assert.InRange(pourcent, taux - 1.2, taux + 1.2);
        }

        [Fact]
        public void La_meme_graine_donne_les_memes_critiques_le_combat_se_rejoue()
        {
            var a = new DadoDeCombate(123);
            var b = new DadoDeCombate(123);
            var sa = Enumerable.Range(0, 200).Select(_ => FightHandler.TirerCritiqueDuMonstre(a, 20)).ToArray();
            var sb = Enumerable.Range(0, 200).Select(_ => FightHandler.TirerCritiqueDuMonstre(b, 20)).ToArray();
            Assert.Equal(sa, sb);
            Assert.Contains(true, sa);
        }

        [Fact]
        public void Un_sort_de_monstre_a_bien_sa_liste_critique_dans_la_base()
        {
            // world.db : le sort 10198 frappe plus fort en critique (19 à 24 au lieu de 13 à 16).
            var normal = EffectEngine.EfectosDeLaTirada(SortDeMonstre, 1, false).Where(e => e.EffectId == 96).ToList();
            var critique = EffectEngine.EfectosDeLaTirada(SortDeMonstre, 1, true).Where(e => e.EffectId == 96).ToList();
            Assert.Single(normal);
            Assert.Single(critique);
            Assert.True(critique[0].DiceNum > normal[0].DiceNum);
        }

        // ── Étape D1b-233p : les sorts à 0 % et la phase 2 du Supervizœuf ─────────────────────

        /// <summary>Le +20 % de critique de la phase 2 (31081 grade 2 : un 115, caractéristique 18, pour tout le combat).</summary>
        private static void PhaseDeux(Fighter supervizoeuf)
            => supervizoeuf.Buffs.Poner(new Buff { EffectId = 115, Caracteristica = 18, Cuanto = 20, CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                                        () => 1);

        [Fact]
        public void Un_sort_a_zero_pour_cent_ne_sort_jamais_en_critique_meme_en_phase_deux()
        {
            // world.db : Bzovolution 31093, Carapabz 31089, Clonabz 31090, Invokabombz 31406, tous à 0 % et
            // sans liste critique. Avant D1b-233p, le 115 de la phase 2 leur donnait 20 % de critiques annoncés.
            var m = Monstre();
            m.MonsterId = 8052;
            PhaseDeux(m);
            Assert.Equal(30, FightHandler.ProbabiliteCritiqueDuMonstre(m, 10, 0, 1, allume: true));   // le 115 compte bien
            Assert.Equal(0, FightHandler.ProbabiliteCritiqueDuMonstre(m, 0, 0, 1, allume: true));
            Assert.Equal(0, FightHandler.ProbabiliteCritiqueDuMonstre(m, 0, 20, 1, allume: true));   // un 287 non plus
            m.CriticalBonus = 50;
            Assert.Equal(0, FightHandler.ProbabiliteCritiqueDuMonstre(m, 0, 0, 1, allume: true));

            var dado = new DadoDeCombate(233);
            Assert.DoesNotContain(true, Enumerable.Range(0, 2_000)
                .Select(_ => FightHandler.TirerCritiqueDuMonstre(dado, FightHandler.ProbabiliteCritiqueDuMonstre(m, 0, 0, 1, allume: true))));
        }

        [Theory]
        [InlineData(40, 60)]   // Bzélan 31084
        [InlineData(30, 50)]   // Abzlation 31092
        public void En_phase_deux_le_Supervizoeuf_a_vingt_pour_cent_de_plus_sur_ses_sorts_a_critique(int duSort, int enPhaseDeux)
        {
            var m = Monstre();
            m.MonsterId = 8052;
            Assert.Equal(duSort, FightHandler.ProbabiliteCritiqueDuMonstre(m, duSort, 0, 1, allume: true));
            PhaseDeux(m);
            Assert.Equal(enPhaseDeux, FightHandler.ProbabiliteCritiqueDuMonstre(m, duSort, 0, 1, allume: true));
        }

        [Fact]
        public void Coupe_un_287_sur_un_sort_a_zero_garde_l_ancien_comportement()
        {
            Assert.Equal(20, FightHandler.ProbabiliteCritiqueDuMonstre(Monstre(), 0, 20, 1, allume: false));
        }
    }
}
