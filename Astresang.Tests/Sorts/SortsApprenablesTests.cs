using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Sorts
{
    /// <summary>Les sorts appris auprès d'un PNJ (étape D1a-53), données comprises.</summary>
    public class SortsApprenablesTests
    {
        private static readonly int[] Gardes = { 413, 9348, 16740, 17295 };

        /// <summary>Les sorts communs appris auprès d'un PNJ (étape D1b-244) : Boomerang Perfide, Cawotte, Marteau de Moon, Chaferfu.</summary>
        private static readonly int[] Communs = { 364, 366, 367, 373 };

        [Fact]
        public void Le_fichier_donne_les_quatre_sorts_gardes_et_quatre_communs()
        {
            Assert.Equal(Gardes.Concat(Communs).OrderBy(s => s), SortsApprenables.Tous.Select(s => s.SpellId).OrderBy(s => s));
        }

        [Fact]
        public void Un_sort_a_apprendre_n_est_pas_donne_d_office()
        {
            var connus = SpellTable.KnownFor(11, 200).Select(k => k.SpellId).ToList();
            Assert.DoesNotContain(connus, Gardes.Contains);
        }

        [Fact]
        public void Un_sort_appris_rejoint_la_liste_et_reste_hors_des_paires()
        {
            foreach (int sort in Gardes)
            {
                var choix = new Dictionary<int, int> { [SpellTable.CleDeSortAppris(sort)] = sort };
                var connu = SpellTable.KnownFor(11, 200, choix).Single(k => k.SpellId == sort);
                Assert.True(connu.Grade > 0);
                Assert.Null(SpellTable.PairOf(sort));
            }
        }

        [Fact]
        public void Un_choix_de_paire_ne_devient_pas_un_sort_appris()
        {
            var sansChoix = SpellTable.KnownFor(11, 200).Count;
            var pair = SpellTable.PairOf(368)!;
            var choix = new Dictionary<int, int> { [pair.Id] = pair.Variant };
            Assert.Equal(sansChoix, SpellTable.KnownFor(11, 200, choix).Count);
        }

        [Fact]
        public void Il_faut_le_niveau_et_tous_les_objets()
        {
            var sort = new SortsApprenables.Sort(1, "x", 1, 1, 180, new[]
            {
                new SortsApprenables.Cout(10, 5), new SortsApprenables.Cout(11, 2),
            });
            Assert.False(SortsApprenables.Possible(sort, 179, _ => 99));
            Assert.False(SortsApprenables.Possible(sort, 180, o => o == 10 ? 5 : 1));
            Assert.True(SortsApprenables.Possible(sort, 180, o => o == 10 ? 5 : 2));
        }

        [Fact]
        public void Chaque_reponse_qui_apprend_est_dans_l_arbre_de_son_pnj()
        {
            var store = NpcDialogueContent.Load(Paths.ContentFile(NpcDialogueContent.AuthoredFile));
            foreach (var sort in SortsApprenables.Tous)
            {
                var arbres = store.Values.Where(d => d.NpcId == sort.Pnj).ToList();
                Assert.Contains(arbres, a => a.Lines.Any(l => l.Choice(sort.Reponse) != null));
                foreach (var arbre in arbres) Assert.Empty(NpcDialogueContent.Complaints(arbre));
            }
        }

        [Fact]
        public void Un_fichier_illisible_n_apprend_rien()
        {
            string f = Path.GetTempFileName();
            try
            {
                File.WriteAllText(f, "{ pas du json");
                Assert.Empty(SortsApprenables.Lire(f));
                Assert.Empty(SortsApprenables.Lire(f + ".absent"));
            }
            finally { File.Delete(f); }
        }
    }
}
