using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Sorts
{
    /// <summary>
    /// Les sorts communs qui se gagnent comme à l'officiel (étape D1b-244) : ni donnés d'office, ni
    /// retirés ; appris (base ou variante), la paire entière revient au personnage.
    /// </summary>
    public class SortsCommunsAGagnerTests
    {
        /// <summary>
        /// Boomerang Perfide, Marteau de Moon, Mantiscroc, Kannibulle, Grunob, Cawotte, Arakne, Chaferfu, et Maîtrise des
        /// Invocations (étape D1b-235, DV.210).
        /// </summary>
        private static readonly int[] AGagner = { 364, 366, 24011, 24015, 369, 367, 370, 373, 18646 };

        private static Dictionary<int, int> Appris(params int[] sorts)
            => sorts.ToDictionary(SpellTable.CleDeSortAppris, s => s);

        [Fact]
        public void Le_fichier_liste_les_neuf_paires_a_gagner()
        {
            Assert.Equal(AGagner.OrderBy(s => s), SpellTable.LireLesAGagner().OrderBy(s => s));
            Assert.Empty(SpellTable.LireLesAGagner().Intersect(SpellTable.LireLesRetires()));
        }

        [Fact]
        public void Une_paire_a_gagner_n_est_pas_donnee_d_office()
        {
            var connus = SpellTable.KnownFor(11, 200).Select(k => k.SpellId).ToList();
            foreach (int b in AGagner)
            {
                var paire = SpellTable.PairOf(b)!;
                Assert.True(SpellTable.SeGagne(paire));
                Assert.DoesNotContain(paire.Base, connus);
                Assert.DoesNotContain(paire.Variant, connus);
            }
            // Libération reste donnée à tous ; Maîtrise des Invocations se gagne depuis D1b-235 (DV.210).
            Assert.Contains(368, connus);
            Assert.False(SpellTable.SeGagne(SpellTable.PairOf(368)!));
        }

        [Fact]
        public void Apprise_la_paire_revient_une_seule_fois_et_sa_variante_se_choisit()
        {
            var paire = SpellTable.PairOf(366)!;   // Marteau de Moon / de Darkli Moon
            var choix = Appris(366);
            var connus = SpellTable.KnownFor(11, 200, choix);
            Assert.Single(connus, k => k.SpellId == paire.Base || k.SpellId == paire.Variant);
            Assert.Equal(paire.Id, connus.Single(k => k.SpellId == 366).PairId);
            Assert.True(SpellTable.EstOuverte(paire, choix));

            choix[paire.Id] = paire.Variant;
            Assert.Contains(SpellTable.KnownFor(11, 200, choix), k => k.SpellId == paire.Variant);
        }

        [Fact]
        public void La_variante_apprise_ouvre_aussi_la_paire()
        {
            var paire = SpellTable.PairOf(370)!;
            Assert.True(SpellTable.EstOuverte(paire, Appris(paire.Variant)));
            Assert.False(SpellTable.EstOuverte(paire, Appris(413)));
            Assert.False(SpellTable.EstOuverte(paire, null));
        }

        [Fact]
        public void Sous_le_niveau_du_sort_la_paire_apprise_attend()
        {
            // Mantiscroc s'ouvre au niveau 60 : appris au 30, il n'est pas encore dans la liste.
            var choix = Appris(24011);
            Assert.DoesNotContain(SpellTable.KnownFor(11, 30, choix), k => k.SpellId == 24011);
            Assert.Contains(SpellTable.KnownFor(11, 60, choix), k => k.SpellId == 24011);
        }

        [Fact]
        public void L_etat_d_un_sort_commun_a_gagner()
        {
            var retires = new HashSet<int> { 24006, 350 };
            (int, int)? Paire(int s) => s is 366 or 24010 ? (366, 24010) : s is 368 or 24029 ? (368, 24029) : null;
            bool Existe(int s) => true;
            bool SeGagne(int b) => b == 366;

            Assert.Equal(EtatSort.Apprenable, EffetsApprentissage.EtatDuSort(366, retires, Paire, _ => false, Existe, SeGagne, _ => true));
            Assert.Equal(EtatSort.TropBas, EffetsApprentissage.EtatDuSort(366, retires, Paire, _ => false, Existe, SeGagne, _ => false));
            Assert.Equal(EtatSort.Connu, EffetsApprentissage.EtatDuSort(366, retires, Paire, s => s == 366, Existe, SeGagne, _ => true));
            Assert.Equal(EtatSort.Connu, EffetsApprentissage.EtatDuSort(24010, retires, Paire, s => s == 24010, Existe, SeGagne, _ => true));
            // Une paire donnée à tous reste connue ; une paire retirée reste retirée.
            Assert.Equal(EtatSort.Connu, EffetsApprentissage.EtatDuSort(368, retires, Paire, _ => false, Existe, SeGagne, _ => true));
            Assert.Equal(EtatSort.Retire, EffetsApprentissage.EtatDuSort(24006, retires, Paire, _ => false, Existe, SeGagne, _ => true));
        }

        [Fact]
        public void Les_elements_donnent_le_parchemin_d_un_sort_a_gagner()
        {
            var elements = SortsCommunsElements.Tous;
            Assert.Equal(new[] { 369, 24011, 24015 }, elements.Select(e => e.Sort).OrderBy(s => s));
            foreach (var e in elements)
            {
                Assert.Contains(e.Sort, AGagner);
                Assert.Same(e, SortsCommunsElements.De(e.Carte, e.Id));
            }
            Assert.Null(SortsCommunsElements.De(1, 1));
        }

        [Fact]
        public void Un_clic_ne_donne_le_parchemin_qu_une_fois()
        {
            Assert.True(SortsCommunsElements.DonneLeParchemin(false, 0));
            Assert.False(SortsCommunsElements.DonneLeParchemin(true, 0));
            Assert.False(SortsCommunsElements.DonneLeParchemin(false, 1));
        }

        [Fact]
        public void Chaque_sort_a_gagner_a_une_obtention_branchee()
        {
            var parPnj = SortsApprenables.Tous.Select(s => s.SpellId).ToHashSet();
            var parElement = SortsCommunsElements.Tous.Select(e => e.Sort).ToHashSet();
            // Maîtrise des Invocations : l'épreuve de Marissa et sa stèle (étape D1b-235, DV.210).
            if (Astresang.Server.Ajouts.Commun.EpreuveMaitriseInvocations.Actuelles is { } epreuve) parElement.Add(epreuve.Sort);
            foreach (int b in AGagner)
            {
                // L'Arakne : le parchemin 721 tombe sur la Gardienne des égouts (données du client).
                Assert.True(parPnj.Contains(b) || parElement.Contains(b) || b == 370, $"sort {b} sans obtention");
            }
        }

        [Fact]
        public void Les_salles_de_sortie_des_cinq_donjons_ont_leur_gardien()
        {
            var attendues = new Dictionary<int, (long Carte, int Pnj, long Reponse)>
            {
                [27] = (157553664, 1384, 8307),
                [46] = (107486208, 763, 78072),
                [47] = (87034370, 6459, 65568),
                [92] = (157291520, 160, 495),
                [100] = (174331392, 3646, 31197),
            };
            foreach (var (donjon, (carte, pnj, reponse)) in attendues)
            {
                Assert.Equal(carte, DungeonEntrances.Fiches[donjon].Sortie);
                var sortie = DungeonEntrances.SortieGardee(pnj, carte);
                Assert.NotNull(sortie);
                Assert.Equal(donjon, sortie!.Donjon);
                Assert.Equal(reponse, sortie.Reponse);
            }
        }
    }
}
