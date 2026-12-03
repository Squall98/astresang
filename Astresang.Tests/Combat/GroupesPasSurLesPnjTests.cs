using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// D1b-214 (essai de la V311) : au Cimetière d'Incarnam (carte 153881600), un groupe de Chafers était posé sur la
    /// case de Klasmor (384) et le cachait. Le placement des groupes ne comptait pas les cases des PNJ, et au démarrage
    /// les groupes sont posés avant que les PNJ soient lus.
    /// </summary>
    [Collection("MapManager")]
    public class GroupesPasSurLesPnjTests
    {
        private readonly ITestOutputHelper _sortie;
        public GroupesPasSurLesPnjTests(ITestOutputHelper sortie) => _sortie = sortie;

        private const long Carte = 999_000_214;
        private const int PnjCase = 20 * 14 + 6;

        // Un bloc de cases marchables : lignes 15 à 25, colonnes 4 à 9 (comme GroupesSurCaseMarchableTests).
        private static IEnumerable<int> Bloc()
        {
            for (int r = 15; r <= 25; r++)
                for (int c = 4; c <= 9; c++) yield return r * 14 + c;
        }

        private static void AvecCarte(long carte, IEnumerable<int> marchables, IEnumerable<int> pnjs, Action test)
        {
            MapManager.WalkableCells[carte] = marchables.ToList();
            foreach (int c in pnjs) Npcs.PonerDelSueno(carte, 1, c, 1);
            try { test(); }
            finally
            {
                MapManager.WalkableCells.Remove(carte);
                if (Npcs.Of(carte) is List<Npcs.Spawn> liste) liste.Clear();
            }
        }

        [Fact]
        public void Les_cases_interieures_n_ont_ni_le_pnj_ni_ses_abords()
            => AvecCarte(Carte, Bloc(), new[] { PnjCase }, () =>
            {
                var cases = MobSpawnManager.GetInnerWalkableCells(Carte);
                Assert.NotEmpty(cases);
                Assert.DoesNotContain(PnjCase, cases);
                Assert.All(cases, c => Assert.True(MapGeometry.Distance(c, PnjCase) > 1, $"case {c} collée au PNJ"));
            });

        [Fact]
        public void Un_groupe_de_la_table_ne_tombe_jamais_sur_le_pnj()
            => AvecCarte(Carte, Bloc(), new[] { PnjCase }, () =>
            {
                for (int i = 0; i < 200; i++)
                {
                    int posee = MobSpawnManager.CaseInterieurePourGroupe(Carte, PnjCase, new int[0], new Random(i));
                    Assert.NotEqual(PnjCase, posee);
                    Assert.True(MapGeometry.Distance(posee, PnjCase) > 1);
                }
            });

        [Fact]
        public void Un_groupe_ecrit_sur_la_case_du_pnj_est_deplace()
            => AvecCarte(Carte, Bloc(), new[] { PnjCase }, () =>
            {
                int posee = MobSpawnManager.CaseMarchablePourGroupe(Carte, PnjCase, new int[0]);
                Assert.NotEqual(PnjCase, posee);
                Assert.True(MapManager.IsCellWalkable(Carte, posee));
            });

        [Fact]
        public void Sur_une_carte_trop_petite_les_abords_restent_permis_mais_pas_le_pnj()
        {
            // Une seule case intérieure possible (8,7 + ses 12 voisines) : le PNJ à côté ne doit pas vider la carte.
            int centre = 15 * 14 + 6;
            var marchables = new HashSet<int> { centre };
            foreach (int o in new[] { -14, 14, -1, 1, -28, 28, -2, 2, -15, -13, 13, 15 }) marchables.Add(centre + o);
            int pnj = centre + 14;
            AvecCarte(Carte + 1, marchables, new[] { pnj }, () =>
            {
                var cases = MobSpawnManager.GetInnerWalkableCells(Carte + 1);
                Assert.Contains(centre, cases);
                Assert.DoesNotContain(pnj, cases);
            });
        }

        [Fact]
        public void Le_reglage_a_zero_ne_garde_que_la_case_du_pnj()
            => AvecCarte(Carte + 2, Bloc(), new[] { PnjCase }, () =>
            {
                Assert.Equal(new HashSet<int> { PnjCase }, MobSpawnManager.AbordsDesPnj(Carte + 2, 0));
                Assert.Equal(5, MobSpawnManager.AbordsDesPnj(Carte + 2, 1).Count);
            });

        [Fact]
        public void Apres_les_pnj_un_groupe_deja_pose_sur_l_un_d_eux_est_ecarte()
            => AvecCarte(Carte + 3, Bloc(), new[] { PnjCase }, () =>
            {
                var groupe = new MobSpawnManager.MobGroup { MobId = -9_214_001, CellId = PnjCase };
                var cartes = (Dictionary<long, List<MobSpawnManager.MobGroup>>)typeof(MobSpawnManager)
                    .GetField("_mapMobs", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                lock (typeof(MobSpawnManager).GetField("_candado", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!)
                    cartes[Carte + 3] = new List<MobSpawnManager.MobGroup> { groupe };
                try
                {
                    Assert.Equal(1, MobSpawnManager.EcarterDesPnj(new[] { Carte + 3 }));
                    Assert.True(MapGeometry.Distance(groupe.CellId, PnjCase) > 1);
                    Assert.Equal(0, MobSpawnManager.EcarterDesPnj(new[] { Carte + 3 }));
                }
                finally
                {
                    lock (typeof(MobSpawnManager).GetField("_candado", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!)
                        cartes.Remove(Carte + 3);
                }
            });

        private const long Cimetiere = 153881600;
        private const int Klasmor = 384;

        /// <summary>
        /// Le vrai monde (base de l'atelier), dans l'ordre du démarrage : cartes, interactifs, groupes, PNJ, puis l'écart.
        /// Toutes les cartes à groupes sont parcourues : aucun groupe sur la case d'un PNJ. Sauté sans la base.
        /// </summary>
        [Fact]
        public void Dans_le_vrai_monde_aucun_groupe_n_est_pose_sur_un_pnj()
        {
            if (!File.Exists(Paths.WorldDb)) return;
            try
            {
                MapManager.Initialize();
                Interactives.Initialize();
                MobSpawnManager.InitializeAndSpawnAll();
                Npcs.Initialize();
            }
            catch (Exception ex) when (ex is IOException || ex is Microsoft.Data.Sqlite.SqliteException)
            {
                return; // base prise par une autre lecture : sauté, pas raté
            }

            Assert.Contains(Npcs.OnMap(Cimetiere), p => p.Cell == Klasmor);

            int SurUnPnj() => MobSpawnManager.TousLesGroupes()
                .Count(x => Npcs.OnMap(x.Carte).Any(p => p.Cell == x.Groupe.CellId));

            int avant = SurUnPnj();
            int cartes = MobSpawnManager.TousLesGroupes().Select(x => x.Carte).Distinct().Count();
            int deplaces = MobSpawnManager.EcarterDesPnj();
            int apres = SurUnPnj();
            int abords = MobSpawnManager.TousLesGroupes()
                .Count(x => MobSpawnManager.AbordsDesPnj(x.Carte).Contains(x.Groupe.CellId));
            _sortie.WriteLine($"{MobSpawnManager.TousLesGroupes().Count} groupes sur {cartes} cartes ; sur un PNJ avant l'écart : {avant}, " +
                              $"déplacés : {deplaces}, sur un PNJ après : {apres}, encore aux abords (carte trop pleine ou écrit à la main) : {abords}.");

            Assert.Equal(0, apres);
            Assert.DoesNotContain(MobSpawnManager.GetMobsForMap(Cimetiere), g => g.CellId == Klasmor);
        }
    }
}
