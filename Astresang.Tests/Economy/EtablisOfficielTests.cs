using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-103 : recettes du métier « Base » faites comme l'officiel. Les établis retrouvés (indice du
    /// client, PNJ de la quête à côté, guides) sont posés dans datos/etablis_quete.json ; les compétences que
    /// l'officiel ne fabrique plus (cautions de dragodindes) sont dans « non_fabricables » et leurs recettes
    /// sortent du catalogue.
    /// </summary>
    [Collection("Etablis de quete")]
    public class EtablisOfficielTests
    {
        [Fact]
        public void Une_competence_non_fabricable_sort_du_catalogue_des_recettes()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"etablis-{System.Guid.NewGuid():N}.json");
            const int competence = 999348;
            try
            {
                File.WriteAllText(fichier, @"{ ""non_fabricables"": { ""999348"": { ""raison"": ""retirée"" }, ""mal"": {} } }");
                var retirees = RecipeManager.NonFabricables(fichier);
                Assert.Equal(new[] { competence }, retirees);

                RecipeManager.Declare(new RecipeDefinition { ResultId = 999000348, JobId = 1, SkillId = competence },
                                      new RecipeIngredient(1, 1));
                Assert.Single(RecipeManager.ForSkill(competence));
                Assert.Equal(1, RecipeManager.Retirer(retirees));
                Assert.Empty(RecipeManager.ForSkill(competence));
                Assert.False(RecipeManager.TryGetByResult(999000348, out _));
                Assert.Equal(0, RecipeManager.Retirer(retirees));   // rien deux fois
            }
            finally { File.Delete(fichier); }
        }

        [Fact]
        public void Un_fichier_absent_ne_retire_rien()
        {
            Assert.Empty(RecipeManager.NonFabricables(Path.Combine(Path.GetTempPath(), "absent-d1b103.json")));
        }

        [Fact]
        public void Les_cautions_ne_sont_plus_fabricables()
        {
            string catalogue = Paths.Resolve(Workshops.UnplacedFile);
            if (!File.Exists(catalogue)) return;
            var retirees = RecipeManager.NonFabricables(catalogue);
            Assert.Equal(new[] { 348 }, retirees);   // Rédiger une caution : recettes retirées en 3.5, objets supprimés en 3.7
            try
            {
                Workshops.Initialize();
                Assert.DoesNotContain(348, Workshops.Unplaced.Keys);
            }
            finally { Workshops.Initialize(); }
        }

        [Fact]
        public void Les_etablis_de_l_officiel_sont_poses_avec_leur_type()
        {
            if (!File.Exists(Paths.Resolve(Workshops.UnplacedFile))) return;
            try
            {
                Workshops.Initialize();
                var attendus = new (long Map, int Element, int Type, int[] Skills)[]
                {
                    (14421249L, 455978, 103, new[] { 151 }),    // Établi Pyrotechnique, Village des Brigandins
                    (81789952L, 538399, -1, new[] { 421 }),     // établi de Peltifera, Kolizéum
                    (128452097L, 485495, 236, new[] { 275 }),   // Pupitre de la Malle aux Trésors
                    (196215816L, 517223, 323, new[] { 372 }),   // Atelier de Nafd
                    (207618060L, 520109, 346, new[] { 384 }),   // Forge de Katana, Terrdala
                    (88083220L, 532236, -1, new[] { 415 }),     // Fabriquer une Idole, [6,3]
                    (145228299L, 486769, 252, new[] { 278, 279, 280, 282, 283, 284 }),   // Atelier des Voyageurs, Xélorium
                };
                foreach (var (map, element, type, skills) in attendus)
                {
                    Assert.True(Workshops.TryGetPlaced(map, element, out var etabli), $"{map}:{element}");
                    Assert.Equal(type, etabli.Type);
                    Assert.Equal(skills, etabli.Skills);
                    Assert.All(skills, s => Assert.DoesNotContain(s, Workshops.Unplaced.Keys));
                }
            }
            finally { Workshops.Initialize(); }
        }
    }
}
