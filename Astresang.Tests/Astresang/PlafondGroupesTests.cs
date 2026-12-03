using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Taille maximale des groupes en zone de départ (étape D1b-182, DV.164).</summary>
    public class PlafondGroupesTests
    {
        private const long CarteIncarnam = 1001, CarteAstrub = 1002, CarteAilleurs = 1003;

        [Fact]
        public void Le_plafond_d_un_groupe_ecrit_compte_les_membres_retenus()
        {
            // D1b-191 : un monstre absent de la base ne prend plus de place sous le plafond.
            MobSpawnManager.MonsterData Monstre(int id) => new() { Id = id, Look = "", Grades = { new MobSpawnManager.MonsterGrade { Level = id } } };
            var monstres = new Dictionary<int, MobSpawnManager.MonsterData> { [1] = Monstre(1), [2] = Monstre(2), [3] = Monstre(3) };
            var ecrits = new[] { 999, 1, 2, 3 }.Select(m => new Astresang.World.Content.MobMemberSpec { MonsterId = m }).ToList();

            var plafonnes = MobSpawnManager.MembresEcrits(7, ecrits, plafond: 2, monstres);
            Assert.Equal(new[] { 1, 2 }, plafonnes.Select(m => m.Monster!.Id));
            Assert.Equal(new[] { 1, 2, 3 }, MobSpawnManager.MembresEcrits(7, ecrits, plafond: 0, monstres).Select(m => m.Monster!.Id));
            Assert.Empty(MobSpawnManager.MembresEcrits(7, ecrits.Take(1), plafond: 2, monstres));
        }

        private static List<int> MonstresConnus()
        {
            // Les ids qui existent vraiment dans la base de monstres.
            MobSpawnManager.EnsureMonsterData();
            return MobSpawnManager.IdsDeMonstres().Take(20).ToList();
        }

        /// <summary>Des tirages avec un plafond LOCAL : jamais l'état global du monde, qu'un test monde lit en même
        /// temps (relecture D1b-189).</summary>
        private static IEnumerable<int> Tailles(long carte, int tirages, Dictionary<long, int> plafonds)
        {
            Func<long, int> plafondDe = c => plafonds.TryGetValue(c, out var t) ? t : 0;
            var monstres = MonstresConnus();
            var cellules = Enumerable.Range(100, 400).ToList();
            for (int i = 0; i < tirages; i++)
            {
                var g = MobSpawnManager.BuildRandomGroup(carte, monstres, cellules, new HashSet<int>(), plafondDe);
                Assert.NotNull(g);
                yield return g!.Members.Count;
            }
        }

        [Fact]
        public void Le_tirage_ne_depasse_jamais_le_plafond_de_sa_zone_et_reste_libre_ailleurs()
        {
            var plafonds = new Dictionary<long, int> { [CarteIncarnam] = 3, [CarteAstrub] = 4 };
            var incarnam = Tailles(CarteIncarnam, 600, plafonds).ToList();
            var astrub = Tailles(CarteAstrub, 600, plafonds).ToList();
            var ailleurs = Tailles(CarteAilleurs, 600, plafonds).ToList();

            Assert.InRange(incarnam.Max(), 1, 3);
            Assert.Equal(new[] { 1, 2, 3 }, incarnam.Distinct().OrderBy(x => x));
            Assert.InRange(astrub.Max(), 1, 4);
            Assert.Equal(new[] { 1, 2, 3, 4 }, astrub.Distinct().OrderBy(x => x));
            // Inchangé ailleurs : de 1 à 8, et on voit des groupes de plus de 4.
            Assert.InRange(ailleurs.Min(), 1, 1);
            Assert.Equal(8, ailleurs.Max());
        }

        [Fact]
        public void Sans_reglage_le_tirage_garde_l_ancien_comportement()
        {
            var tailles = Tailles(CarteIncarnam, 600, new Dictionary<long, int>()).ToList();
            Assert.Equal(1, tailles.Min());
            Assert.Equal(8, tailles.Max());
        }

        [Fact]
        public void Le_fichier_donne_les_plafonds_par_sous_zone_et_un_fichier_vide_aucun()
        {
            var dossier = Path.Combine(Path.GetTempPath(), "plafond-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            try
            {
                var f = Path.Combine(dossier, "p.json");
                File.WriteAllText(f, """
                    { "plafonds": [ { "taille_max": 3, "sous_zones": [450, 442] },
                                    { "taille_max": 4, "sous_zones": [95] },
                                    { "taille_max": 99, "sous_zones": [7] },
                                    { "taille_max": 0, "sous_zones": [8] } ] }
                    """);
                var p = PlafondGroupes.Lire(f);
                Assert.Equal(3, p.TailleMax(450));
                Assert.Equal(3, p.TailleMax(442));
                Assert.Equal(4, p.TailleMax(95));
                Assert.Equal(8, p.TailleMax(7));   // jamais au-dessus de 8
                Assert.Equal(0, p.TailleMax(8));   // 0 = pas de plafond
                Assert.Equal(0, p.TailleMax(1));

                File.WriteAllText(f, """{ "plafonds": [] }""");
                Assert.True(PlafondGroupes.Lire(f).EstVide);
                File.WriteAllText(f, "pas du json");
                Assert.True(PlafondGroupes.Lire(f, _ => { }).EstVide);
                Assert.True(PlafondGroupes.Lire(Path.Combine(dossier, "absent.json")).EstVide);
            }
            finally { Directory.Delete(dossier, true); }
        }

        [Fact]
        public void Le_fichier_livre_plafonne_incarnam_a_3_et_astrub_a_4()
        {
            var p = PlafondGroupes.Lire(Astresang.Launcher.Paths.ContentFile(PlafondGroupes.AuthoredFile));
            foreach (var s in new[] { 450, 442, 443, 445, 778, 449, 444, 20663 }) Assert.Equal(3, p.TailleMax(s)); // 20663 : Champs d'Incarnam dans MapPositions (D1b-193)
            Assert.Equal(4, p.TailleMax(95));
            Assert.Equal(0, p.TailleMax(98)); // Champs d'Astrub : inchangé
        }
    }
}
