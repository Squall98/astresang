using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// D1b-204 (tests du responsable) : un groupe de la table posé sur une case que le jeu ne marche pas flottait
    /// dans le vide (Route des âmes, case 288). Il est reposé sur une case marchable, intérieure et libre.
    /// </summary>
    [Collection("MapManager")]
    public class GroupesSurCaseMarchableTests
    {
        private const long Carte = 999_000_204;

        private static void AvecCarte(IEnumerable<int> marchables, System.Action test)
        {
            MapManager.WalkableCells[Carte] = marchables.ToList();
            try { test(); }
            finally { MapManager.WalkableCells.Remove(Carte); }
        }

        // Un bloc de cases marchables au milieu de la carte : lignes 15 à 25, colonnes 4 à 9. La case 30 (ligne 2) est dans le vide.
        private static IEnumerable<int> Bloc()
        {
            for (int r = 15; r <= 25; r++)
                for (int c = 4; c <= 9; c++) yield return r * 14 + c;
        }

        [Fact]
        public void Une_case_marchable_est_gardee()
            => AvecCarte(Bloc(), () => Assert.Equal(20 * 14 + 6, MobSpawnManager.CaseMarchablePourGroupe(Carte, 20 * 14 + 6, new int[0])));

        [Fact]
        public void Une_case_dans_le_vide_est_reposee_sur_une_case_marchable()
            => AvecCarte(Bloc(), () =>
            {
                int posee = MobSpawnManager.CaseMarchablePourGroupe(Carte, 30, new int[0]);
                Assert.True(MapManager.IsCellWalkable(Carte, posee));
                Assert.NotEqual(30, posee);
            });

        [Fact]
        public void Elle_evite_une_case_deja_prise_par_un_autre_groupe()
            => AvecCarte(Bloc(), () =>
            {
                int premiere = MobSpawnManager.CaseMarchablePourGroupe(Carte, 30, new int[0]);
                int seconde = MobSpawnManager.CaseMarchablePourGroupe(Carte, 30, new[] { premiere });
                Assert.NotEqual(premiere, seconde);
                Assert.True(MapManager.IsCellWalkable(Carte, seconde));
            });

        [Fact]
        public void Sans_donnees_de_cases_rien_ne_change()
            => Assert.Equal(288, MobSpawnManager.CaseMarchablePourGroupe(Carte + 1, 288, new int[0]));
            // D1b-209 : la case 350 de l'Aire de l'envol est marchable (le bord du portail) mais pas un endroit pour un groupe.
        [Fact]
        public void Un_groupe_de_la_table_va_sur_une_case_interieure_meme_si_la_sienne_est_marchable()
            => AvecCarte(Bloc(), () =>
            {
                int bord = 15 * 14 + 4; // coin du bloc : marchable, pas intérieure
                Assert.True(MapManager.IsCellWalkable(Carte, bord));
                int posee = MobSpawnManager.CaseInterieurePourGroupe(Carte, bord, new int[0], new System.Random(1));
                Assert.Contains(posee, MobSpawnManager.GetInnerWalkableCells(Carte));
            });

        [Fact]
        public void Deux_groupes_de_la_table_ne_prennent_pas_la_meme_case()
            => AvecCarte(Bloc(), () =>
            {
                var prises = new List<int>();
                for (int i = 0; i < 4; i++) prises.Add(MobSpawnManager.CaseInterieurePourGroupe(Carte, 350, prises, new System.Random(i)));
                Assert.Equal(prises.Count, prises.Distinct().Count());
            });
    }
}
